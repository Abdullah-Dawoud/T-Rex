using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trex.Core.Spino;

/// <summary>Timings of one turn, in milliseconds; -1 where a step didn't happen.</summary>
public sealed record SpinoTimings(
    [property: JsonPropertyName("heard_ms")] long HeardMs = -1,
    [property: JsonPropertyName("first_word_ms")] long FirstWordMs = -1,
    [property: JsonPropertyName("first_action_ms")] long FirstActionMs = -1,
    [property: JsonPropertyName("total_ms")] long TotalMs = -1,
    [property: JsonPropertyName("path")] string Path = "")
{
    /// <summary>A short line for the chat, like "heard 310ms · first word 420ms · acted 450ms · total 980ms · deepseek-v4.1-flash-free".</summary>
    public string Line()
    {
        var parts = new List<string>();
        if (HeardMs >= 0) parts.Add($"heard {HeardMs}ms");
        if (FirstWordMs >= 0) parts.Add($"first word {FirstWordMs}ms");
        if (FirstActionMs >= 0) parts.Add($"acted {FirstActionMs}ms");
        if (TotalMs >= 0) parts.Add($"total {TotalMs}ms");
        if (Path.Length > 0) parts.Add(Path == "instant" ? "instant, no model" : Path);
        return string.Join(" · ", parts);
    }
}

/// <summary>One line of the Spino conversation as it is kept on disk.</summary>
public sealed record SpinoHistoryEntry(
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("from_person")] bool FromPerson,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("timings")] SpinoTimings? Timings = null,
    [property: JsonPropertyName("actions")] IReadOnlyList<string>? Actions = null)
{
    /// <summary>The same actions as the calls they were, so the model sees later what it really did.</summary>
    [JsonPropertyName("calls"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<SpinoPastCall>? Calls { get; init; }
}

/// <summary>
/// One Spino chat, kept on this computer next to Spino's contacts, one JSON line per message: chats/{id}.jsonl in the Spino folder
/// (history.jsonl for the single chat older versions kept). Only the newest <see cref="Keep"/> lines are kept.
/// </summary>
public sealed class SpinoHistory
{
    public const int Keep = 1000;
    // One lock for every history in the app: the same chat can be open twice (the list reads its title while a reply is being added).
    private static readonly Lock Gate = new();
    private readonly string _folder;

    public SpinoHistory(string folder) : this(folder, null) { }

    public SpinoHistory(string folder, string? chatId)
    {
        ChatId = chatId;
        DataFolder = folder;
        _folder = chatId is null ? folder : Path.Combine(folder, "chats");
        FilePath = Path.Combine(_folder, chatId is null ? "history.jsonl" : chatId + ".jsonl");
    }

    /// <summary>Spino's data folder the chat is kept in.</summary>
    public string DataFolder { get; }

    /// <summary>The chat this history belongs to; null for the old single history.</summary>
    public string? ChatId { get; }

    public string FilePath { get; }

    public IReadOnlyList<SpinoHistoryEntry> Load(int newest = 300)
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath)) return [];
            var entries = new List<SpinoHistoryEntry>();
            foreach (var line in ReadShared(FilePath).TakeLast(newest))
            {
                try { if (JsonSerializer.Deserialize<SpinoHistoryEntry>(line) is { } entry) entries.Add(entry); }
                catch (JsonException) { }
            }
            return entries;
        }
    }

    public void Add(SpinoHistoryEntry entry)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(_folder);
            Retry(() =>
            {
                using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + "\n"));
            });
            var info = new FileInfo(FilePath);
            if (info.Length > 600_000)
            {
                var kept = ReadShared(FilePath).TakeLast(Keep).ToList();
                var temporary = FilePath + ".tmp";
                File.WriteAllLines(temporary, kept, new UTF8Encoding(false));
                Retry(() => File.Move(temporary, FilePath, overwrite: true));
            }
        }
    }

    /// <summary>The file's lines without locking anyone out: a reader used to make the next message fail to save.</summary>
    internal static List<string> ReadShared(string path, int most = int.MaxValue)
    {
        var lines = new List<string>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (lines.Count < most && reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }

    /// <summary>A sync client or a virus scanner can hold the file for a moment: a message is not lost over that.</summary>
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (IOException) when (attempt < 6) { Thread.Sleep(20 * attempt); }
        }
    }

    public void Clear()
    {
        lock (Gate) { if (File.Exists(FilePath)) File.Delete(FilePath); }
    }
}

/// <summary>A Spino chat in the list on the Spino side: its id, a title from its first request, and when it last changed.</summary>
public sealed record SpinoChat(string Id, string Title, DateTimeOffset Updated);

/// <summary>
/// Spino's chats, each in its own file under chats/ in the Spino folder. A new chat has no file until its first message, so an
/// empty "new chat" never fills the list. The single history older versions kept becomes the first chat.
/// </summary>
public sealed class SpinoChats(string folder)
{
    public string Folder => Path.Combine(folder, "chats");

    public static string NewId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

    public static bool IsValidId(string? id) => id is { Length: > 0 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public SpinoHistory Open(string id) => IsValidId(id) ? new SpinoHistory(folder, id) : throw new ArgumentException("Not a chat id.", nameof(id));

    public IReadOnlyList<SpinoChat> List()
    {
        MoveOldHistory();
        if (!Directory.Exists(Folder)) return [];
        var chats = new List<SpinoChat>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.jsonl"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (!IsValidId(id)) continue;
            try
            {
                var info = new FileInfo(file);
                if (info.Length == 0) continue;
                chats.Add(new SpinoChat(id, Title(file), new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (IOException) { }
        }
        return chats.OrderByDescending(chat => chat.Updated).ThenByDescending(chat => chat.Id, StringComparer.Ordinal).ToList();
    }

    public void Delete(string id)
    {
        if (!IsValidId(id)) return;
        var file = Path.Combine(Folder, id + ".jsonl");
        if (File.Exists(file)) File.Delete(file);
    }

    /// <summary>The first thing the person said, shortened; "محادثة" when they said nothing yet.</summary>
    private static string Title(string file)
    {
        foreach (var line in SpinoHistory.ReadShared(file, 20))
        {
            try
            {
                if (JsonSerializer.Deserialize<SpinoHistoryEntry>(line) is { FromPerson: true, Text: { Length: > 0 } text })
                {
                    text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    return text.Length > 42 ? text[..42].TrimEnd() + "…" : text;
                }
            }
            catch (JsonException) { }
        }
        return "محادثة";
    }

    private void MoveOldHistory()
    {
        var old = Path.Combine(folder, "history.jsonl");
        try
        {
            if (!File.Exists(old)) return;
            if (new FileInfo(old).Length == 0) { File.Delete(old); return; }
            Directory.CreateDirectory(Folder);
            var stamp = File.GetLastWriteTimeUtc(old).ToString("yyyyMMdd-HHmmss");
            File.Move(old, Path.Combine(Folder, stamp + "-old0.jsonl"), overwrite: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
