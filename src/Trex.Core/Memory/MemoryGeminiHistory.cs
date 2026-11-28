using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Sessions;
namespace Trex.Core.Memory;

/// <summary>Selected Gemini chats directory only; upstream ConversationRecord JSONL subset inspected 2026-10-21.
/// No CLI resume, hash-directory guessing, recursive home scanning, or reasoning retention.</summary>
public sealed class GeminiLocalHistoryReader(string selectedChatsDirectory)
{
    public static string ProjectHash(string project) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(project))).ToLowerInvariant();
    public async Task<HistoryPage> ListAsync(string project, CancellationToken token = default)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(10)); token = budget.Token;
        var directory = new DirectoryInfo(Path.GetFullPath(selectedChatsDirectory));
        if (!directory.Exists || directory.LinkTarget is not null) throw new ArgumentException("Choose a real Gemini project chats directory.");
        var files = directory.EnumerateFiles("session-*", SearchOption.TopDirectoryOnly).Where(f => f.Extension is ".jsonl" or ".json").Take(1000).ToArray();
        var sessions = new List<HistorySession>(); var unsupported = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested(); MemorySelectedFiles.DemandRegular(file.FullName);
            if (file.Length > 32 * 1024 * 1024) { unsupported++; continue; }
            try
            {
                var metadata = await MetadataAsync(file.FullName, token).ConfigureAwait(false);
                if (OpenCodeExportImporter.Text(metadata, "projectHash", 512) != ProjectHash(project)) continue;
                if (metadata.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "subagent") continue;
                var id = OpenCodeExportImporter.Text(metadata, "sessionId", 512);
                if (!DateTimeOffset.TryParse(OpenCodeExportImporter.Text(metadata, "startTime", 128), out var created)) throw new JsonException("Invalid Gemini metadata time.");
                var title = metadata.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String ? summary.GetString()! : "Gemini session " + id;
                if (title.Length > 4096) throw new JsonException("Oversized Gemini summary.");
                sessions.Add(new(id, title, project, created, "Gemini selected local text snapshot; tools/reasoning/attachments omitted; projectHash matched official SHA256(root) function", file.FullName));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException) { unsupported++; }
        }
        return new(sessions.OrderByDescending(s => s.CreatedAt).Take(100).ToArray(), null, $"Selected directory only; at most 1000 files scanned in a 10-second budget and 100 matching summaries shown; {unsupported} unsupported/oversized files excluded. This is not exhaustive; use a selected export for older/unlisted sessions. Unknown project hashes stay unassigned.");
    }
    private static async Task<JsonElement> MetadataAsync(string file, CancellationToken token)
    {
        if (Path.GetExtension(file) == ".json")
        {
            if (new FileInfo(file).Length > 2 * 1024 * 1024) throw new NotSupportedException("Legacy Gemini JSON exceeds 2 MiB.");
            using var legacy = JsonDocument.Parse(await File.ReadAllTextAsync(file, token).ConfigureAwait(false), new JsonDocumentOptions { MaxDepth = 64 }); return legacy.RootElement.Clone();
        }
        using var reader = new StreamReader(file); var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
        if (line is null || line.Length > 256 * 1024) throw new NotSupportedException("Gemini JSONL header is absent or oversized.");
        using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 }); return doc.RootElement.Clone();
    }
    public async Task<ImportedConversation> ReadAsync(HistorySession selected, string project, CancellationToken token = default)
    {
        if (!SessionStore.SamePath(selected.ProjectPath, project) || selected.SelectedFile is null) throw new UnauthorizedAccessException("Gemini session is not assigned to this project.");
        var file = Path.GetFullPath(selected.SelectedFile); var directory = Path.GetFullPath(selectedChatsDirectory);
        if (!SessionStore.SamePath(Path.GetDirectoryName(file)!, directory)) throw new UnauthorizedAccessException("Session is outside the selected chats directory.");
        MemorySelectedFiles.DemandRegular(file);
        if (new FileInfo(file).Length > 32 * 1024 * 1024) throw new NotSupportedException("Gemini source exceeds 32 MiB.");
        var metadata = await MetadataAsync(file, token).ConfigureAwait(false);
        if (OpenCodeExportImporter.Text(metadata, "sessionId", 512) != selected.Id || OpenCodeExportImporter.Text(metadata, "projectHash", 512) != ProjectHash(project)) throw new UnauthorizedAccessException("Gemini session identity or project changed.");
        if (Path.GetExtension(file) == ".json") return new GeminiSessionImporter().Parse(await File.ReadAllTextAsync(file, token).ConfigureAwait(false)).Single();
        var messages = new Dictionary<string, ImportedMessage>(StringComparer.Ordinal); var order = new List<string>();
        using var reader = new StreamReader(file); var lineNumber = 0;
        while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (++lineNumber > 50000 || line.Length > 256 * 1024) throw new JsonException("Gemini JSONL record exceeds limits.");
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 }); var root = document.RootElement; OpenCodeExportImporter.ValidateProperties(root);
            if (root.TryGetProperty("sessionId", out _))
            {
                if (OpenCodeExportImporter.Text(root, "sessionId", 512) != selected.Id || OpenCodeExportImporter.Text(root, "projectHash", 512) != ProjectHash(project)) throw new JsonException("Mixed Gemini session metadata.");
                if (root.TryGetProperty("messages", out var initial)) foreach (var item in initial.EnumerateArray()) Add(item);
            }
            else if (root.TryGetProperty("$rewindTo", out var rewind))
            {
                var id = rewind.GetString(); var at = order.IndexOf(id ?? "");
                if (at < 0) { order.Clear(); messages.Clear(); }
                else { foreach (var remove in order.Skip(at).ToArray()) messages.Remove(remove); order.RemoveRange(at, order.Count - at); }
            }
            else if (root.TryGetProperty("$patch", out var patch))
            {
                if (patch.TryGetProperty("id", out _)) Patch(patch);
                if (patch.TryGetProperty("updates", out var updates)) foreach (var update in updates.EnumerateArray()) Patch(update);
                if (patch.TryGetProperty("removeIds", out var removed)) foreach (var value in removed.EnumerateArray()) { var id = value.GetString()!; messages.Remove(id); order.Remove(id); }
                if (patch.TryGetProperty("orderIds", out var ordered))
                {
                    var ids = ordered.EnumerateArray().Select(e => e.GetString() ?? throw new JsonException("Invalid Gemini ordering ID.")).ToArray();
                    if (ids.Length > 10000 || ids.Distinct().Count() != ids.Length) throw new JsonException("Ambiguous Gemini message ordering.");
                    var prefix = order.Except(ids).ToArray(); order.Clear(); order.AddRange(prefix); order.AddRange(ids.Where(messages.ContainsKey));
                }
            }
            else if (root.TryGetProperty("$set", out var set))
            {
                if (set.TryGetProperty("sessionId", out var sessionId) && sessionId.GetString() != selected.Id || set.TryGetProperty("projectHash", out var hash) && hash.GetString() != ProjectHash(project)) throw new JsonException("Gemini metadata update changed identity.");
                if (set.TryGetProperty("messages", out var reset)) { order.Clear(); messages.Clear(); foreach (var item in reset.EnumerateArray()) Add(item); }
            }
            else if (root.TryGetProperty("id", out _)) Add(root);
            else throw new NotSupportedException("Unsupported Gemini JSONL record; no partial successful import.");
            if (messages.Count > 10000 || messages.Values.Sum(m => m.Text.Length) > 2 * 1024 * 1024) throw new JsonException("Normalized Gemini transcript exceeds limits.");
        }
        var output = order.Where(messages.ContainsKey).Select(id => messages[id]).Where(m => m.Text.Length > 0).ToArray();
        if (output.Length == 0) throw new NotSupportedException("No visible Gemini transcript text.");
        return new("gemini", selected.Id, selected.Title, selected.CreatedAt, output, "Gemini upstream ConversationRecord JSONL/patch/rewind subset observed 2026-10-21; selected local visible text only; tools/reasoning/attachments omitted; no cloud Apps access");

        void Add(JsonElement item)
        {
            var type = OpenCodeExportImporter.Text(item, "type", 64);
            var id = OpenCodeExportImporter.Text(item, "id", 512);
            if (type is not ("user" or "gemini" or "info" or "error" or "warning")) throw new JsonException("Unsupported Gemini message type.");
            if (type is not ("user" or "gemini")) return;
            if (!item.TryGetProperty("content", out var content)) throw new JsonException("Missing Gemini content.");
            var text = Text(content);
            if (!DateTimeOffset.TryParse(OpenCodeExportImporter.Text(item, "timestamp", 128), out var at)) throw new JsonException("Invalid Gemini message time.");
            if (!messages.ContainsKey(id)) order.Add(id);
            messages[id] = new(id, type == "user" ? "user" : "assistant", text, at);
        }
        void Patch(JsonElement patch)
        {
            var id = OpenCodeExportImporter.Text(patch, "id", 512);
            if (messages.TryGetValue(id, out var message) && patch.TryGetProperty("content", out var content)) messages[id] = message with { Text = Text(content) };
        }
    }
    private static string Text(JsonElement content)
    {
        var text = content.ValueKind == JsonValueKind.String ? content.GetString()! : content.ValueKind == JsonValueKind.Array
            ? string.Join('\n', content.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("text", out _)).Select(p => OpenCodeExportImporter.Text(p, "text", 200000, true)))
            : throw new JsonException("Unsupported Gemini content type.");
        if (text.Length > 200000) throw new JsonException("Gemini text exceeds 200,000 characters."); return text;
    }
}
