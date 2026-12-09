using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Trex.Core.Attachments;
using Trex.Core.Memory;
using Trex.Core.Projects;
using SkiaSharp;

namespace Trex.Desktop.Pages;

internal sealed record ArtifactPreviewVersion(string File, DateTime Modified, long Bytes, string Digest);
internal sealed record ArtifactPreviewObservation(string Path, DateTime? Modified, long? Bytes, string Digest, bool Intermediate);
internal sealed record ArtifactPreviewCapture(ArtifactPreviewObservation Artifact, ArtifactPreviewVersion[] Versions, bool Current);

internal sealed class ArtifactPreviewCache(string root)
{
    private const int VersionsPerArtifact = 8;
    private const int MaximumEntries = 128;
    private const long MaximumBytes = 256 * 1024 * 1024;
    private static readonly SemaphoreSlim Worker = new(1);

    public async Task<ArtifactPreviewCapture> CaptureAsync(string project, ArtifactPreviewObservation artifact, CancellationToken token)
    {
        await Worker.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Capture(project, artifact, token), token).ConfigureAwait(false); }
        finally { Worker.Release(); }
    }

    public Task<ArtifactPreviewVersion[]> HistoryAsync(string project, string path, CancellationToken token) => Task.Run(() =>
    {
        if (!ProjectScanner.IsInside(project, path) || !Directory.Exists(root)) return [];
        try
        {
            MemorySelectedFiles.DemandRegular(root);
            return ReadVersions(Identity(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException)
        { return []; }
    }, token);

    private async Task<ArtifactPreviewCapture> Capture(string project, ArtifactPreviewObservation artifact, CancellationToken token)
    {
        if (!ProjectScanner.IsInside(project, artifact.Path)) return new(artifact, [], false);
        var prefix = Identity(artifact.Path);
        var timeline = Array.Empty<ArtifactPreviewVersion>();
        string? staging = null;
        try
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root);
            MemorySelectedFiles.DemandRegular(root);
            timeline = ReadVersions(prefix);
            MemorySelectedFiles.DemandRegular(artifact.Path);
            var source = new FileInfo(artifact.Path);
            if (!source.Exists || source.Length <= 0
                || artifact.Modified is { } modified && modified != source.LastWriteTimeUtc
                || artifact.Bytes is { } length && length != source.Length)
                return new(artifact, timeline, false);

            var stamp = source.LastWriteTimeUtc;
            var bytes = source.Length;
            var extension = Path.GetExtension(artifact.Path).ToLowerInvariant();
            if (bytes > FilePreviewService.MaxPreviewBytes)
            {
                if (artifact.Intermediate || ArtifactFormats.For(artifact.Path).Viewer != ArtifactViewer.Media
                    || bytes > PreviewLimits.MaxVideoBytes) return new(artifact, timeline, false);
                var complete = HasCompleteMediaContainer(artifact.Path);
                if (artifact.Digest.Length == 64)
                {
                    await using var media = await InlineVideoPlayer.OpenVerifiedAsync(artifact.Path, artifact.Digest, token).ConfigureAwait(false);
                    complete = true;
                }
                source.Refresh();
                return new(artifact, [], complete && source.Length == bytes && source.LastWriteTimeUtc == stamp);
            }
            staging = Path.Combine(root, $".{Guid.NewGuid():N}{extension}");
            await using (var input = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous))
            await using (var copy = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                if (input.Length != bytes) return new(artifact, timeline, false);
                var buffer = new byte[81920];
                long remaining = bytes;
                while (remaining > 0)
                {
                    var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token).ConfigureAwait(false);
                    if (count == 0) return new(artifact, timeline, false);
                    await copy.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    remaining -= count;
                }
                source.Refresh();
                if (input.Length != bytes || source.LastWriteTimeUtc != stamp) return new(artifact, timeline, false);
            }
            string digest;
            await using (var copy = File.OpenRead(staging))
                digest = Convert.ToHexString(await SHA256.HashDataAsync(copy, token).ConfigureAwait(false));
            if (artifact.Digest.Length == 64 && !digest.Equals(artifact.Digest, StringComparison.OrdinalIgnoreCase))
                return new(artifact, timeline, false);
            var latest = timeline.FirstOrDefault();
            if (latest?.Digest == digest) return new(artifact, timeline, true);
            if (!await ValidateAsync(staging, artifact.Digest.Length == 64, token).ConfigureAwait(false)) return new(artifact, timeline, false);
            token.ThrowIfCancellationRequested();
            var copyPath = Path.Combine(root, $"{prefix}-{DateTime.UtcNow.Ticks}-{stamp.Ticks}-{digest}{extension}");
            File.Move(staging, copyPath);
            Trim(prefix);
            return new(artifact, ReadVersions(prefix), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException
            or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException or FormatException
            or KeyNotFoundException or IndexOutOfRangeException)
        { return new(artifact, timeline, false); }
        finally { if (staging is not null) TryDelete(staging); }
    }

    /// <summary>
    /// Whether the live file and a saved version hold the same bytes: the length and the SHA-256, never a timestamp. A copied file keeps its old
    /// time and a touched file gets a new one without changing a byte, so time cannot decide whether what is on screen is the file.
    /// </summary>
    internal static async Task<bool> SameContentAsync(string path, ArtifactPreviewVersion version, CancellationToken token)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != version.Bytes || version.Digest.Length != 64) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous);
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            return digest.Equals(version.Digest, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static string Identity(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)));
    }

    private ArtifactPreviewVersion[] ReadVersions(string prefix) =>
        Entries(prefix + "-*").OrderByDescending(item => item.Name, StringComparer.Ordinal).Take(VersionsPerArtifact)
            .Select(item =>
            {
                var parts = Path.GetFileNameWithoutExtension(item.Name).Split('-');
                return parts.Length == 4 && parts[3].Length == 64 && long.TryParse(parts[2], out var ticks)
                    && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks
                    ? new ArtifactPreviewVersion(item.FullName, new DateTime(ticks, DateTimeKind.Utc), item.Length, parts[3]) : null;
            }).OfType<ArtifactPreviewVersion>().ToArray();

    private IEnumerable<FileInfo> Entries(string pattern) => new DirectoryInfo(root).EnumerateFiles(pattern,
        new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true });

    private void Trim(string prefix)
    {
        foreach (var old in Entries(prefix + "-*").OrderByDescending(file => file.Name, StringComparer.Ordinal).Skip(VersionsPerArtifact))
            TryDelete(old.FullName);
        long bytes = 0;
        var index = 0;
        foreach (var file in Entries("*-*").OrderByDescending(item => item.CreationTimeUtc))
            if (++index > MaximumEntries || (bytes += file.Length) > MaximumBytes) TryDelete(file.FullName);
        foreach (var temporary in Entries(".*").Where(item => item.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
            TryDelete(temporary.FullName);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<bool> ValidateAsync(string path, bool producerVerified, CancellationToken token)
    {
        var format = ArtifactFormats.For(path);
        switch (format.Viewer)
        {
            case ArtifactViewer.Image:
                using (var codec = SKCodec.Create(path))
                {
                    if (codec is null || codec.Info is not { Width: > 0, Height: > 0 } info
                        || (long)info.Width * info.Height > 16_000_000) return false;
                    using var pixels = new SKBitmap(new SKImageInfo(info.Width, info.Height));
                    return codec.GetPixels(pixels.Info, pixels.GetPixels()) == SKCodecResult.Success;
                }
            case ArtifactViewer.Mesh:
                var extension = Path.GetExtension(path).ToLowerInvariant();
                // FBX and PLY are read by the bundled web viewer, not by the built-in readers, so their own opening bytes are checked
                // here instead of the file being decoded as glTF and thrown away as unreadable.
                if (extension is ".fbx" or ".ply") return HasMeshSignature(path, extension);
                var mesh = extension switch
                {
                    ".stl" => StlMesh.Read(path, token),
                    ".obj" => StlMesh.ReadObj(path, token),
                    _ => StlMesh.ReadGltf(path, token),
                };
                return mesh.TriangleCount > 0;
            case ArtifactViewer.Media:
                return producerVerified || HasCompleteMediaContainer(path);
            case ArtifactViewer.NativeProject:
                return producerVerified || Path.GetExtension(path) == ".blend" && CompleteBlenderFile(path, token);
            case ArtifactViewer.Text:
            case ArtifactViewer.Vector:
            case ArtifactViewer.Document:
                if (!CompleteDocument(path)) return false;
                return (await FilePreviewService.LoadAsync(path, token).ConfigureAwait(false)).Supported;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a file opens the way its own format has to open. A PLY begins with its "ply" line and a format line; an FBX begins with
    /// either the binary header or the ASCII comment line. Nothing here decodes the model, so a damaged one is reported by the viewer.
    /// </summary>
    private static bool HasMeshSignature(string path, string extension)
    {
        using var file = File.OpenRead(path);
        var head = new byte[128];
        var read = file.Read(head, 0, head.Length);
        var text = Encoding.Latin1.GetString(head, 0, read);
        return extension == ".ply"
            ? text.StartsWith("ply", StringComparison.Ordinal) && text.Contains("format", StringComparison.Ordinal)
            : text.StartsWith("Kaydara FBX Binary", StringComparison.Ordinal) || text.StartsWith("; FBX", StringComparison.Ordinal);
    }

    private static bool CompleteDocument(string path)
    {
        var extension = Path.GetExtension(path);
        if (extension == ".pdf")
        {
            using var file = File.OpenRead(path);
            var tail = new byte[Math.Min(file.Length, 1024)];
            file.Seek(-tail.Length, SeekOrigin.End);
            file.ReadExactly(tail);
            return Encoding.Latin1.GetString(tail).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal);
        }
        var main = extension switch
        {
            ".docx" => "word/document.xml", ".pptx" => "ppt/presentation.xml", ".xlsx" => "xl/workbook.xml",
            _ => "",
        };
        if (main.Length == 0) return true;
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry("[Content_Types].xml") is not null && zip.GetEntry(main) is { Length: > 0 };
    }

    private static bool HasCompleteMediaContainer(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        if (input.Length < header.Length) return false;
        input.ReadExactly(header);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".wav")
            return header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WAVE"u8)
                && BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8L == input.Length;
        if (extension is not (".mp4" or ".m4a") || !header[4..8].SequenceEqual("ftyp"u8)) return false;
        input.Position = 0;
        var media = false;
        var movie = false;
        for (var index = 0; index < 4096 && input.Length - input.Position >= 8; index++)
        {
            var start = input.Position;
            input.ReadExactly(header[..8]);
            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length < 8 || length > input.Length - start) return false;
            media |= header[4..8].SequenceEqual("mdat"u8) && length > 8;
            movie |= header[4..8].SequenceEqual("moov"u8) && length > 8;
            input.Position = start + length;
        }
        return media && movie && input.Position == input.Length;
    }

    private static bool CompleteBlenderFile(string path, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        if (input.Length < 32) return false;
        input.ReadExactly(header[..12]);
        if (!header[..7].SequenceEqual("BLENDER"u8) || header[7] is not ((byte)'-' or (byte)'_')
            || header[8] is not ((byte)'v' or (byte)'V')) return false;
        var headerSize = header[7] == '-' ? 24 : 20;
        var littleEndian = header[8] == 'v';
        var hasSchema = false;
        for (var index = 0; index < 500_000 && input.Length - input.Position >= headerSize; index++)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(header[..headerSize]);
            var length = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(header[4..])
                : BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            if (length > input.Length - input.Position) return false;
            if (header[..4].SequenceEqual("ENDB"u8)) return hasSchema && length == 0 && input.Position == input.Length;
            hasSchema |= header[..4].SequenceEqual("DNA1"u8) && length > 0;
            input.Seek(length, SeekOrigin.Current);
        }
        return false;
    }
}
