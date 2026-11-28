using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

internal static class WorkspaceMcpFiles
{
    private const int MaxText = 32768;
    private const int MaxFile = 32 * 1024 * 1024;
    internal const int DefaultIoLimitMiB = 2048;
    internal const int MaxChunk = 32768;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1)).ToArray();

    internal static SemaphoreSlim Gate(string root)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return Gates[(int)((uint)comparer.GetHashCode(Path.TrimEndingDirectorySeparator(root)) % Gates.Length)];
    }

    internal static async Task<object> InspectAsync(string path, CancellationToken token)
    {
        if (Directory.Exists(path)) return new { exists = true, directory = true };
        if (!File.Exists(path)) return new { exists = false };
        var info = new FileInfo(path);
        return new { exists = true, bytes = info.Length, modifiedUtc = info.LastWriteTimeUtc,
            sha256 = info.Length <= MaxFile ? await HashAsync(path, token).ConfigureAwait(false) : null };
    }

    internal static async Task<object> ReadAsync(string path, CancellationToken token)
    {
        var bytes = await ReadBytesAsync(path, 16384, token).ConfigureAwait(false);
        return new { text = Utf8.GetString(bytes), sha256 = Hash(bytes) };
    }

    internal static async Task<object> ReadChunkAsync(string path, long offset, int count, string? expectedVersion, CancellationToken token)
    {
        if (offset < 0 || count is < 1 or > MaxChunk) throw new ArgumentException("Supply a nonnegative byte offset and 1–32768 bytes.");
        using var source = File.OpenRead(path);
        var size = source.Length;
        var version = FileVersion(path, size);
        if (expectedVersion is not null && expectedVersion != version)
            throw new IOException("version_conflict: the file changed since the previous chunk.");
        if (offset > size) throw new ArgumentException("The byte offset exceeds the file size.");
        source.Position = offset;
        var bytes = new byte[(int)Math.Min(count, size - offset)];
        await source.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (FileVersion(path, source.Length) != version) throw new IOException("version_conflict: the file changed while reading.");
        return new { encoding = "base64", offset, nextOffset = offset + bytes.Length, size,
            endOfFile = offset + bytes.Length == size, version, data = Convert.ToBase64String(bytes) };
    }

    private static string FileVersion(string path, long length) => FormattableString.Invariant($"{length}:{File.GetLastWriteTimeUtc(path).Ticks}");

    internal static async Task<object> SearchAsync(string root, string directory, string query, bool contents,
        Func<string, bool> visible, CancellationToken token)
    {
        if (query.Length is < 1 or > 256) throw new ArgumentException("Search text must be 1–256 characters.");
        var pending = new Queue<string>();
        var matches = new List<string>();
        pending.Enqueue(directory);
        var visited = 0;
        long remaining = MaxFile;
        var truncated = false;
        while (pending.TryDequeue(out var folder))
        {
            MemorySelectedFiles.DemandRegular(folder);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                if (++visited > 10000 || matches.Count >= 30) return new { matches, truncated = true };
                if (!visible(path)) continue;
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Enqueue(path);
                    continue;
                }
                if (contents)
                {
                    var length = new FileInfo(path).Length;
                    if (length > remaining) { truncated = true; continue; }
                    remaining -= Math.Max(1, length);
                    try
                    {
                        if (!await ContainsTextAsync(path, length, query, token).ConfigureAwait(false)) continue;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { continue; }
                }
                else if (!Path.GetFileName(path).Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                matches.Add(Path.GetRelativePath(root, path));
            }
        }
        return new { matches, truncated };
    }

    private static async Task<bool> ContainsTextAsync(string path, long limit, string query, CancellationToken token)
    {
        using var source = new BoundedReadStream(File.OpenRead(path), limit);
        using var reader = new StreamReader(source, Utf8, detectEncodingFromByteOrderMarks: false);
        var buffer = new char[8192 + query.Length];
        var tail = 0;
        while (await reader.ReadAsync(buffer.AsMemory(tail, 8192), token).ConfigureAwait(false) is var read && read > 0)
        {
            var available = tail + read;
            var text = buffer.AsSpan(0, available);
            if (text.Contains('\0')) return false;
            if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            tail = Math.Min(query.Length - 1, available);
            text[^tail..].CopyTo(buffer);
        }
        return false;
    }

    internal static async Task<string> CreateAsync(string path, string content, Action authorize, CancellationToken token)
    {
        var bytes = Encode(content);
        await PublishAsync(path, bytes, null, authorize, token).ConfigureAwait(false);
        return Hash(bytes);
    }

    internal static Task WriteConfigurationAsync(string path, string content, string? expected, Action authorize, CancellationToken token)
        => PublishAsync(path, Utf8.GetBytes(content), expected, authorize, token);

    internal static async Task<string> PatchAsync(string path, string expected, JsonElement edits, Action authorize, CancellationToken token)
    {
        var original = await ReadBytesAsync(path, MaxText, token).ConfigureAwait(false);
        DemandVersion(expected, Hash(original));
        if (edits.ValueKind != JsonValueKind.Array || edits.GetArrayLength() is < 1 or > 20)
            throw new ArgumentException("Supply 1–20 exact text edits.");
        var text = Utf8.GetString(original);
        foreach (var edit in edits.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var oldText = edit.GetProperty("old_text").GetString() ?? "";
            var newText = edit.GetProperty("new_text").GetString() ?? "";
            if (oldText.Length == 0) throw new ArgumentException("Each old_text must be nonempty.");
            var position = text.IndexOf(oldText, StringComparison.Ordinal);
            if (position < 0 || text.LastIndexOf(oldText, StringComparison.Ordinal) != position)
                throw new IOException("patch_conflict: each old_text must match exactly once.");
            text = string.Concat(text.AsSpan(0, position), newText, text.AsSpan(position + oldText.Length));
            if (text.Length > MaxText) throw new ArgumentException("Patched text exceeds the 32 KiB limit.");
        }
        var bytes = Encode(text);
        await PublishAsync(path, bytes, expected, authorize, token).ConfigureAwait(false);
        return Hash(bytes);
    }

    internal static async Task<string> CopyAsync(string source, string destination, string expected, Action authorize,
        CancellationToken token, long budget, Action<long>? progress = null)
    {
        var temporary = TemporaryPath(destination);
        var owns = false;
        try
        {
            authorize();
            using var input = File.OpenRead(source);
            CheckBudget(input, budget);
            var version = FileVersion(source, input.Length);
            string hash;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                owns = true;
                hash = await TransferAsync(input, output, budget, progress, token).ConfigureAwait(false);
                DemandVersion(expected, hash);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            if (FileVersion(source, input.Length) != version) throw new IOException("version_conflict: source changed during copy.");
            token.ThrowIfCancellationRequested();
            authorize();
            File.Move(temporary, destination, overwrite: false);
            owns = false;
            return hash;
        }
        finally { if (owns) File.Delete(temporary); }
    }

    internal static async Task<string> MoveAsync(string source, string destination, string expected, Action authorize, CancellationToken token, long budget)
    {
        var hash = await HashAsync(source, token, budget).ConfigureAwait(false);
        DemandVersion(expected, hash);
        token.ThrowIfCancellationRequested();
        authorize();
        File.Move(source, destination, overwrite: false);
        return hash;
    }

    internal static async Task<string> HashAsync(string path, CancellationToken token, long budget = MaxFile, Action<long>? progress = null)
    {
        using var source = File.OpenRead(path);
        CheckBudget(source, budget);
        var version = FileVersion(path, source.Length);
        var sha = await TransferAsync(source, null, budget, progress, token).ConfigureAwait(false);
        if (FileVersion(path, source.Length) != version) throw new IOException("version_conflict: file changed during hashing.");
        return sha;
    }

    private static void CheckBudget(FileStream source, long budget)
    {
        if (source.Length > budget) throw new IOException($"File exceeds the {budget}-byte workspace I/O budget.");
    }

    private static async Task<string> TransferAsync(Stream source, Stream? output, long budget, Action<long>? progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        long reported = 0;
        while (await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var read && read > 0)
        {
            total += read;
            if (total > budget) throw new IOException($"File grew beyond the {budget}-byte workspace I/O budget.");
            hash.AppendData(buffer, 0, read);
            if (output is not null) await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            if (total - reported >= Math.Max(16 * 1024 * 1024, budget / 100))
            {
                progress?.Invoke(total);
                reported = total;
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<byte[]> ReadBytesAsync(string path, int limit, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new IOException($"File exceeds the {limit}-byte operation limit.");
        using var source = new BoundedReadStream(stream, limit);
        using var bytes = new MemoryStream((int)stream.Length);
        await source.CopyToAsync(bytes, token).ConfigureAwait(false);
        return bytes.ToArray();
    }

    private static byte[] Encode(string text)
    {
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > MaxText) throw new ArgumentException("Text exceeds the 32 KiB limit.");
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void DemandVersion(string expected, string actual)
    {
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("version_conflict: file SHA-256 changed. Read the current file before retrying.");
    }

    private static async Task PublishAsync(string path, byte[] bytes, string? expected, Action authorize, CancellationToken token)
    {
        var temporary = TemporaryPath(path);
        var ownsTemporary = false;
        try
        {
            authorize();
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                ownsTemporary = true;
                await file.WriteAsync(bytes, token).ConfigureAwait(false);
                await file.FlushAsync(token).ConfigureAwait(false);
            }
            if (expected is not null) DemandVersion(expected, await HashAsync(path, token).ConfigureAwait(false));
            token.ThrowIfCancellationRequested();
            authorize();
            if (expected is null) File.Move(temporary, path, overwrite: false);
            else File.Replace(temporary, path, null);
            ownsTemporary = false;
        }
        finally { if (ownsTemporary) File.Delete(temporary); }
    }

    private static string TemporaryPath(string destination) =>
        Path.Combine(Path.GetDirectoryName(destination)!, ".trex-mcp-" + Guid.NewGuid().ToString("N") + ".tmp");
}
