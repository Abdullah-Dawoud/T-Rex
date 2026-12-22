using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trex.Core;

/// <summary>JSON settings for every file T-Rex stores (snake_case, enums as strings).</summary>
public static class Json
{
    private static readonly object[] WriteLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    public static readonly JsonSerializerOptions Options = Create(indented: true);
    public static readonly JsonSerializerOptions Compact = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        WriteIndented = indented,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Reading untrusted files: bound nesting.
        MaxDepth = 64,
    };

    /// <summary>
    /// Writes JSON atomically (temp file then replace), so a crash never leaves a half-written file. With <paramref name="ownerOnly"/> the file
    /// is created readable only by the user on Unix (0600), for content such as transcripts. On Windows the flag does nothing: the file
    /// inherits the ACL of its folder, which is the profile the app runs in (see docs/SECURITY.md). Narrowing that ACL needs a Windows-only
    /// security package this build does not depend on, and a half-applied ACL can leave the folder unreadable by its owner.
    /// </summary>
    public static void WriteFile<T>(string path, T value, bool ownerOnly = false) =>
        WriteAtomic(path, stream => JsonSerializer.Serialize(stream, value, Options), ownerOnly);

    /// <summary>Writes JSON that was already serialized, with the same atomic replace as <see cref="WriteFile{T}"/>.</summary>
    public static void WriteFileBytes(string path, byte[] json, bool ownerOnly = false) =>
        WriteAtomic(path, stream => stream.Write(json), ownerOnly);

    private static void WriteAtomic(string path, Action<Stream> write, bool ownerOnly)
    {
        path = Path.GetFullPath(path);
        lock (WriteLocks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % WriteLocks.Length])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                // Everything T-Rex writes is the user's alone: the temporary file is created 0600 and keeps that mode when it replaces the target.
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = Platform.OwnerOnly.FileMode;
                using (var stream = new FileStream(temp, options))
                {
                    write(stream);
                    stream.Flush(flushToDisk: true);
                }
                ReplaceWithRetry(temp, path);
            }
            finally
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// Windows can deny a replace for a moment while a scanner, indexer or reader holds the destination open.
    /// A short bounded retry keeps one such blip from failing a save; a lasting denial still throws.
    /// </summary>
    private static void ReplaceWithRetry(string temp, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(temp, path, overwrite: true); return; }
            catch (Exception ex) when (attempt < 6 && ex is IOException or UnauthorizedAccessException)
            { Thread.Sleep(20 * attempt); }
        }
    }

    public static T? ReadFile<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(EarlierNames.Upgrade(File.ReadAllText(path)), Options) : null;
}
