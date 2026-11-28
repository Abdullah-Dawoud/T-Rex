using System.IO.Compression;
namespace Trex.Core.Memory;
public sealed record ExportArchiveEntry(string Name, long Bytes);

/// <summary>Reads allowlisted JSON entries in place; never extracts an archive to the filesystem.</summary>
public static class MemoryExportArchive
{
    public const long MaxBytes = 512L * 1024 * 1024;
    public static IReadOnlyList<ExportArchiveEntry> List(string path)
    {
        MemorySelectedFiles.DemandRegular(path);
        using var archive = ZipFile.OpenRead(path); return Inspect(archive);
    }
    private static IReadOnlyList<ExportArchiveEntry> Inspect(ZipArchive archive)
    {
        if (archive.Entries.Count > 10000) throw new ArgumentException("Archive exceeds 10,000 entries.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var result = new List<ExportArchiveEntry>(); long total = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Contains("..") || name.Contains('\0') || !names.Add(name)
                || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new ArgumentException("Archive has traversal, links or ambiguous duplicate entries.");
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Nested archives are not supported.");
            var file = name.Split('/').Last();
            if (file is not ("conversations.json" or "My Activity.json" or "MyActivity.json")) continue;
            total = checked(total + entry.Length);
            if (total > MaxBytes || entry.Length > 1024 * 1024 && entry.Length / Math.Max(1, entry.CompressedLength) > 200) throw new ArgumentException("Relevant archive contents exceed 512 MiB or safe compression limits.");
            result.Add(new(entry.FullName, entry.Length));
        }
        if (result.Count == 0) throw new ArgumentException("No supported conversations.json or Gemini My Activity JSON entry. HTML/scripts and attachments are never opened.");
        return result;
    }
    public static Task<Stream> OpenSelectedAsync(string path, string entryName, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); MemorySelectedFiles.DemandRegular(path);
        var archive = ZipFile.OpenRead(path);
        try
        {
            var selected = Inspect(archive).SingleOrDefault(e => e.Name == entryName) ?? throw new ArgumentException("Select one allowlisted archive entry.");
            Stream stream = new BoundedReadStream(archive.GetEntry(selected.Name)!.Open(), selected.Bytes, archive);
            return Task.FromResult(stream);
        }
        catch { archive.Dispose(); throw; }
    }
}

public static class MemorySelectedFiles
{
    public static void DemandRegular(string file)
    {
        for (FileSystemInfo? info = new FileInfo(Path.GetFullPath(file)); info is not null; info = info is FileInfo f ? f.Directory : ((DirectoryInfo)info).Parent)
            if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Linked selected paths are not followed. Choose the actual regular file.");
    }
}

internal sealed class BoundedReadStream(Stream inner, long limit, IDisposable? owner = null) : Stream
{
    private long _read;
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => limit;
    public override long Position { get => _read; set => throw new NotSupportedException(); }
    private int Count(int count) { _read += count; if (_read > limit) throw new IOException("Selected input exceeds its bounded size."); return count; }
    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, (int)Math.Min(count, Math.Max(1, limit - _read + 1))));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        => Count(await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, Math.Max(1, limit - _read + 1))], token).ConfigureAwait(false));
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); owner?.Dispose(); } base.Dispose(disposing); }
    public override async ValueTask DisposeAsync() { await inner.DisposeAsync().ConfigureAwait(false); owner?.Dispose(); GC.SuppressFinalize(this); }
}
