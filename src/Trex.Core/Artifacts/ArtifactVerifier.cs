using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Trex.Core.Artifacts;

public enum ArtifactCheck { Valid, Invalid, NotChecked }

public sealed record ArtifactCheckResult(string Path, ArtifactCheck Check, string Detail)
{
    public override string ToString() => $"{System.IO.Path.GetFileName(Path)}: {Check} - {Detail}";
}

/// <summary>
/// Structural checks per file type. They prove a file is well formed and non-trivial. They do not
/// prove it shows what the user asked for; results say so by naming what was and was not checked.
/// </summary>
public static class ArtifactVerifier
{
    public static ArtifactCheckResult Verify(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new(path, ArtifactCheck.Invalid, "file does not exist");
            if (info.Length == 0 && MayBeEmpty(info.Name)) return new(path, ArtifactCheck.NotChecked, "file is empty, which is normal for this kind of file");
            if (info.Length == 0) return new(path, ArtifactCheck.Invalid, "file is empty");
            return System.IO.Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".blend" => Blend(path, info.Length),
                ".glb" => Glb(path, info.Length),
                ".png" => Png(path, info.Length),
                ".jpg" or ".jpeg" => Jpeg(path, info.Length),
                ".mp4" or ".mov" or ".m4a" or ".m4v" => IsoMedia(path, info.Length),
                ".wav" => Wav(path, info.Length),
                ".stl" => Stl(path, info.Length),
                ".obj" => Obj(path),
                ".py" => Python(path),
                _ => new(path, ArtifactCheck.NotChecked, "no structural check for this file type; existence only"),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(path, ArtifactCheck.Invalid, "file could not be read: " + ex.Message); }
    }

    /// <summary>Files that say what they have to say by being there: a program's error log with no errors in it, a package marker.</summary>
    private static bool MayBeEmpty(string name) => name is "__init__.py" or ".gitkeep" or ".keep" or ".nojekyll" or "py.typed"
        || System.IO.Path.GetExtension(name).ToLowerInvariant() is ".log" or ".out" or ".err" or ".lock";

    private static byte[] Head(string path, int count)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[count];
        var read = 0;
        while (read < count) { var n = stream.Read(buffer, read, count - read); if (n == 0) break; read += n; }
        return buffer[..read];
    }

    private static ArtifactCheckResult Blend(string path, long length)
    {
        var head = Head(path, 12);
        if (head.Length >= 4 && (head[0] == 0x1F && head[1] == 0x8B || head[0] == 0x28 && head[1] == 0xB5 && head[2] == 0x2F && head[3] == 0xFD))
            return new(path, ArtifactCheck.NotChecked, "compressed .blend; header not inspected. Reopening in Blender was not verified");
        if (head.Length < 12 || Encoding.ASCII.GetString(head, 0, 7) != "BLENDER")
            return new(path, ArtifactCheck.Invalid, "missing BLENDER file header");
        if (length < 1024) return new(path, ArtifactCheck.Invalid, "too small to hold a scene");
        return new(path, ArtifactCheck.Valid, $"valid Blender header (file version {Encoding.ASCII.GetString(head, 9, 3)}, {length:N0} bytes). Reopening in Blender was not verified here");
    }

    /// <summary>Validates the GLB container and its JSON chunk, and requires at least one mesh.</summary>
    public static ArtifactCheckResult Glb(string path, long length)
    {
        var head = Head(path, 20);
        if (head.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(head) != 0x46546C67)
            return new(path, ArtifactCheck.Invalid, "missing glTF binary header");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8));
        if (version != 2) return new(path, ArtifactCheck.Invalid, $"unsupported glTF version {version}");
        if (declared != length) return new(path, ArtifactCheck.Invalid, $"declared length {declared} differs from file size {length}: truncated or padded");
        var chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12));
        if (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(16)) != 0x4E4F534A || chunkLength == 0 || 20L + chunkLength > length)
            return new(path, ArtifactCheck.Invalid, "first chunk is not valid JSON scene data");
        if (chunkLength > 16 * 1024 * 1024) return new(path, ArtifactCheck.NotChecked, "scene JSON too large to inspect");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(20, SeekOrigin.Begin);
        var json = new byte[chunkLength];
        stream.ReadExactly(json);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            int Count(string name) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;
            int meshes = Count("meshes"), nodes = Count("nodes"), scenes = Count("scenes");
            if (meshes == 0) return new(path, ArtifactCheck.Invalid, "valid container but it holds no meshes");
            if (scenes == 0 || nodes == 0) return new(path, ArtifactCheck.Invalid, "valid container but it has no scene or nodes");
            return new(path, ArtifactCheck.Valid, $"valid GLB 2.0: {meshes} mesh(es), {nodes} node(s), {Count("materials")} material(s). Visual match to the request was not verified");
        }
        catch (JsonException) { return new(path, ArtifactCheck.Invalid, "scene JSON does not parse"); }
    }

    private static ArtifactCheckResult Png(string path, long length)
    {
        var head = Head(path, 33);
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (head.Length < 33 || !head.AsSpan(0, 8).SequenceEqual(signature) || Encoding.ASCII.GetString(head, 12, 4) != "IHDR")
            return new(path, ArtifactCheck.Invalid, "not a readable PNG");
        var width = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(16));
        var height = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(20));
        if (width == 0 || height == 0) return new(path, ArtifactCheck.Invalid, "PNG has zero size");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(Math.Max(0, length - 12), SeekOrigin.Begin);
        var tail = new byte[12];
        stream.ReadExactly(tail);
        if (Encoding.ASCII.GetString(tail, 4, 4) != "IEND") return new(path, ArtifactCheck.Invalid, "PNG is truncated (no IEND chunk)");
        return new(path, ArtifactCheck.Valid, $"readable PNG {width}x{height}. Image content was not inspected");
    }

    private static ArtifactCheckResult Python(string path) =>
        string.IsNullOrWhiteSpace(File.ReadAllText(path)) ? new(path, ArtifactCheck.Invalid, "script has no content")
            : new(path, ArtifactCheck.NotChecked, "script exists; it was not executed or compiled here");

    private static ArtifactCheckResult Jpeg(string path, long length)
    {
        var head = Head(path, 3);
        if (head.Length < 3 || head[0] != 0xFF || head[1] != 0xD8) return new(path, ArtifactCheck.Invalid, "missing JPEG start marker");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(Math.Max(0, length - 2), SeekOrigin.Begin);
        var tail = new byte[2]; stream.ReadExactly(tail);
        return tail[0] == 0xFF && tail[1] == 0xD9 ? new(path, ArtifactCheck.Valid, $"JPEG with start and end markers ({length:N0} bytes). Image content was not inspected")
            : new(path, ArtifactCheck.Invalid, "JPEG is truncated (no end marker)");
    }

    /// <summary>
    /// MP4, MOV and M4A: the top-level boxes must be well formed and add up to the file size, and the file must hold a movie header
    /// (moov) and media data. A render killed before the index was written is reported as invalid. Duration and the video and audio
    /// tracks are reported. Decoding and playback are not tested.
    /// </summary>
    private static ArtifactCheckResult IsoMedia(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long position = 0, moovAt = -1, moovSize = 0; bool ftyp = false, moov = false, mdat = false, first = true;
        while (position + 8 <= length)
        {
            stream.Seek(position, SeekOrigin.Begin);
            var header = new byte[16]; var read = stream.Read(header, 0, 16);
            if (read < 8) break;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header); var type = Encoding.ASCII.GetString(header, 4, 4);
            if (size == 1 && read >= 16) size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            else if (size == 0) size = length - position;
            if (size < 8 || position + size > length) return new(path, ArtifactCheck.Invalid, $"box '{type}' at {position} is cut off: the file is truncated or was not finalized");
            if (first && type != "ftyp") return new(path, ArtifactCheck.Invalid, "does not start with an ftyp box");
            first = false;
            if (type == "ftyp") ftyp = true;
            else if (type == "moov") { moov = true; moovAt = position; moovSize = size; }
            else if (type == "mdat") mdat = true;
            position += size;
        }
        if (position != length) return new(path, ArtifactCheck.Invalid, "trailing bytes after the last box");
        if (!ftyp || !moov) return new(path, ArtifactCheck.Invalid, "no movie index (moov): the file was not finalized");
        if (!mdat) return new(path, ArtifactCheck.Invalid, "no media data (mdat)");
        if (moovSize > 32 * 1024 * 1024) return new(path, ArtifactCheck.NotChecked, "movie index too large to inspect");
        stream.Seek(moovAt, SeekOrigin.Begin);
        var data = new byte[moovSize]; stream.ReadExactly(data);
        int video = 0, audio = 0; double seconds = 0;
        for (var i = 8; i + 8 <= data.Length; i++)
        {
            if (data[i] == (byte)'h' && data[i + 1] == (byte)'d' && data[i + 2] == (byte)'l' && data[i + 3] == (byte)'r' && i + 16 <= data.Length)
            {
                var handler = Encoding.ASCII.GetString(data, i + 12, 4);
                if (handler == "vide") video++; else if (handler == "soun") audio++;
            }
            if (seconds == 0 && data[i] == (byte)'m' && data[i + 1] == (byte)'v' && data[i + 2] == (byte)'h' && data[i + 3] == (byte)'d' && i + 24 <= data.Length)
            {
                if (data[i + 4] == 0) { var scale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i + 16)); var dur = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i + 20)); if (scale > 0) seconds = (double)dur / scale; }
                else if (i + 36 <= data.Length) { var scale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i + 24)); var dur = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(i + 28)); if (scale > 0) seconds = (double)dur / scale; }
            }
        }
        if (video + audio == 0) return new(path, ArtifactCheck.Invalid, "the movie index lists no audio or video track");
        return new(path, ArtifactCheck.Valid, $"well-formed MP4/MOV container: {seconds:0.0} s, {video} video track(s), {audio} audio track(s), {length:N0} bytes. Decoding, picture and sound quality were not verified");
    }

    /// <summary>PCM or float WAV: header, format and data chunk must be consistent, and the sound must not be silent.</summary>
    private static ArtifactCheckResult Wav(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var riff = new byte[12];
        if (stream.Read(riff, 0, 12) < 12 || Encoding.ASCII.GetString(riff, 0, 4) != "RIFF" || Encoding.ASCII.GetString(riff, 8, 4) != "WAVE")
            return new(path, ArtifactCheck.Invalid, "missing RIFF/WAVE header");
        int channels = 0, bits = 0, rate = 0, tag = 0; long dataAt = -1, dataSize = 0;
        while (stream.Position + 8 <= length)
        {
            var chunk = new byte[8]; stream.ReadExactly(chunk);
            var id = Encoding.ASCII.GetString(chunk, 0, 4); long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
            if (id == "fmt " && size >= 16)
            {
                var fmt = new byte[16]; stream.ReadExactly(fmt);
                tag = BinaryPrimitives.ReadUInt16LittleEndian(fmt); channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt.AsSpan(4)); bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(14));
                stream.Seek(size - 16 + (size & 1), SeekOrigin.Current);
            }
            else if (id == "data") { dataAt = stream.Position; dataSize = size; break; }
            else stream.Seek(size + (size & 1), SeekOrigin.Current);
        }
        if (channels == 0 || rate == 0 || bits == 0) return new(path, ArtifactCheck.Invalid, "no usable fmt chunk");
        if (dataAt < 0) return new(path, ArtifactCheck.Invalid, "no data chunk");
        var available = Math.Min(dataSize == 0xFFFFFFFF ? length - dataAt : dataSize, length - dataAt);
        if (available <= 0) return new(path, ArtifactCheck.Invalid, "the data chunk is empty");
        var seconds = (double)available / (rate * channels * (bits / 8));
        // Peak over blocks spread through the file, so silence is caught without reading a long file.
        double peak = 0; var buffer = new byte[64 * 1024]; var step = Math.Max(buffer.Length, available / 64);
        for (long at = 0; at < available; at += step)
        {
            stream.Seek(dataAt + at, SeekOrigin.Begin);
            var n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, available - at));
            if (bits == 16) for (var i = 0; i + 1 < n; i += 2) peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i))) / 32768.0);
            else if (bits == 8) for (var i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buffer[i] - 128) / 128.0);
            else if (bits == 32 && tag == 3) for (var i = 0; i + 3 < n; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(buffer, i)));
            else { peak = 1; break; }
        }
        if (peak < 0.001) return new(path, ArtifactCheck.Invalid, $"audio of {seconds:0.0} s is silent in the sampled parts");
        return new(path, ArtifactCheck.Valid, $"WAV {seconds:0.0} s, {rate} Hz, {channels} channel(s), {bits}-bit, peak about {20 * Math.Log10(peak):0} dBFS in the sampled parts. Speech content was not verified");
    }

    private static ArtifactCheckResult Stl(string path, long length)
    {
        var head = Head(path, 84);
        if (head.Length >= 84)
        {
            var triangles = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(80));
            if (triangles > 0 && length == 84 + 50L * triangles) return new(path, ArtifactCheck.Valid, $"binary STL with {triangles:N0} triangles");
        }
        var text = File.ReadAllText(path);
        return text.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase) && text.Contains("endsolid", StringComparison.OrdinalIgnoreCase) && text.Contains("facet", StringComparison.OrdinalIgnoreCase)
            ? new(path, ArtifactCheck.Valid, "ASCII STL with facets") : new(path, ArtifactCheck.Invalid, "neither a binary STL of the declared size nor an ASCII STL with facets");
    }

    private static ArtifactCheckResult Obj(string path)
    {
        int vertices = 0, faces = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith("v ", StringComparison.Ordinal)) vertices++;
            else if (line.StartsWith("f ", StringComparison.Ordinal)) faces++;
        }
        return vertices > 0 && faces > 0 ? new(path, ArtifactCheck.Valid, $"OBJ with {vertices:N0} vertices and {faces:N0} faces") : new(path, ArtifactCheck.Invalid, "OBJ has no vertices or no faces");
    }
}
