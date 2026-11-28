using System.Text.Json;

namespace Trex.Core.Memory;

/// <summary>
/// Imports an explicitly selected OpenCode CLI JSON session export, observed against v1.2.27.
/// Only ordinary transcript text is searchable. Other parts remain source evidence in RawJson.
/// Does not discover sessions, open provider databases, or fetch attachment URLs.
/// </summary>
public sealed class OpenCodeExportImporter : IConversationImporter
{
    public string Provider => "opencode";

    public IEnumerable<ImportedConversation> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 2 * 1024 * 1024)
            throw new ArgumentException("OpenCode export exceeds 2 MiB. Export a smaller session.", nameof(json));
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = document.RootElement;
        ValidateProperties(root);
        var info = Object(root, "info");
        var sessionId = Text(info, "id", 512);
        var title = Text(info, "title", 4096, allowEmpty: true);
        var version = Text(info, "version", 128);
        var created = Created(info);
        // Export includes reverted history. Until a branch-selection UI exists, refuse to guess.
        if (info.TryGetProperty("revert", out var revert) && revert.ValueKind != JsonValueKind.Null)
            throw new JsonException("Reverted OpenCode sessions require explicit branch selection and are not supported.");
        var messages = Array(root, "messages", 10000);
        var result = new List<ImportedMessage>();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var partIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var message in messages.EnumerateArray())
        {
            var messageInfo = Object(message, "info");
            var messageId = Text(messageInfo, "id", 512);
            if (Text(messageInfo, "sessionID", 512) != sessionId)
                throw new JsonException("OpenCode message belongs to another session.");
            var role = Text(messageInfo, "role", 32);
            if (role is not ("user" or "assistant")) throw new JsonException("Unsupported OpenCode message role.");
            if (ids.ContainsKey(messageId)) throw new JsonException("Duplicate OpenCode message ID.");
            if (role == "assistant")
            {
                var parent = Text(messageInfo, "parentID", 512);
                if (!ids.TryGetValue(parent, out var parentRole) || parentRole != "user")
                    throw new JsonException("OpenCode assistant parent is missing or ambiguous.");
            }
            ids.Add(messageId, role);
            var at = Created(messageInfo);
            var text = new List<string>();
            var attachments = new List<string>();
            foreach (var part in Array(message, "parts", 1000).EnumerateArray())
            {
                if (!partIds.Add(Text(part, "id", 512))) throw new JsonException("Duplicate OpenCode part ID.");
                if (Text(part, "sessionID", 512) != sessionId || Text(part, "messageID", 512) != messageId)
                    throw new JsonException("OpenCode part belongs to another message or session.");
                var type = Text(part, "type", 64);
                if (type == "text")
                {
                    var content = Text(part, "text", 200000, allowEmpty: true);
                    if (!Flag(part, "synthetic") && !Flag(part, "ignored")) text.Add(content);
                }
                else if (type == "file")
                {
                    if (attachments.Count >= 30) throw new JsonException("Too many OpenCode attachments.");
                    var mime = Text(part, "mime", 256);
                    _ = Text(part, "url", 200000, allowEmpty: true);
                    var filename = part.TryGetProperty("filename", out _) ? Text(part, "filename", 4096, allowEmpty: true) : null;
                    // Preserve display metadata only. Even data: payloads and local URLs are never opened.
                    attachments.Add(JsonSerializer.Serialize(new { type = "file", filename, mime, available = false }));
                }
            }
            var body = string.Join("\n", text);
            if (body.Length > 200000) throw new JsonException("OpenCode message text exceeds the import limit.");
            var summary = Flag(messageInfo, "summary");
            if (!summary && (body.Length != 0 || attachments.Count != 0))
                result.Add(new ImportedMessage(messageId, role, body, at, attachments.ToArray()));
        }
        var metadata = JsonSerializer.Serialize(new
        {
            format = "opencode-cli-export", observedSchema = "v1.2.27", sourceVersion = version,
            excludedParts = "reasoning,tools,synthetic,ignored,compaction summaries; retained in source snapshot",
        });
        yield return new ImportedConversation(Provider, sessionId, title, created, result, metadata, root.GetRawText());
    }

    internal static JsonElement Object(JsonElement parent, string key)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Object)
            throw new JsonException("Missing or invalid OpenCode object field.");
        return value;
    }

    internal static JsonElement Array(JsonElement parent, string key, int limit)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() > limit) throw new JsonException("Missing, invalid or oversized OpenCode array.");
        return value;
    }

    internal static string Text(JsonElement parent, string key, int limit, bool allowEmpty = false)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            throw new JsonException("Missing or invalid OpenCode text field.");
        var text = value.GetString()!;
        if (text.Length > limit || (!allowEmpty && string.IsNullOrWhiteSpace(text)))
            throw new JsonException("Empty or oversized OpenCode text field.");
        return text;
    }

    private static bool Flag(JsonElement parent, string key)
    {
        if (!parent.TryGetProperty(key, out var value)) return false;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException("Invalid OpenCode boolean field.");
        return value.GetBoolean();
    }

    private static DateTimeOffset Created(JsonElement parent)
    {
        var time = Object(parent, "time");
        if (!time.TryGetProperty("created", out var value) || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var ms) || ms is < 0 or > 253402300799999)
            throw new JsonException("Invalid OpenCode creation timestamp.");
        return DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }

    internal static void ValidateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name)) throw new JsonException("Duplicate JSON property in OpenCode export.");
                ValidateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) ValidateProperties(child);
    }
}

/// <summary>
/// Reads an explicitly selected Codex rollout JSONL snapshot. Format evidence: rust-v0.77.0
/// protocol RolloutLine/SessionMeta/ResponseItem. This is a transcript subset, not a restore adapter.
/// Compacted or rolled-back histories are rejected until explicit branch selection is implemented.
/// </summary>
public sealed class CodexRolloutImporter : IConversationImporter
{
    public string Provider => "codex";

    public IEnumerable<ImportedConversation> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 2 * 1024 * 1024) throw new ArgumentException("Codex rollout exceeds 2 MiB.", nameof(json));
        using var reader = new StringReader(json);
        string? sessionId = null;
        string? version = null;
        var created = DateTimeOffset.UnixEpoch;
        var messages = new List<ImportedMessage>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (lineNumber > 20000 || line.Length > 256 * 1024) throw new JsonException("Oversized Codex rollout record.");
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 });
            var root = document.RootElement;
            OpenCodeExportImporter.ValidateProperties(root);
            var type = OpenCodeExportImporter.Text(root, "type", 128);
            var at = Timestamp(root);
            var payload = OpenCodeExportImporter.Object(root, "payload");
            if (type == "session_meta")
            {
                if (sessionId is not null || messages.Count != 0) throw new JsonException("Multiple or misplaced Codex session headers.");
                sessionId = OpenCodeExportImporter.Text(payload, "id", 512);
                if (!Guid.TryParse(sessionId, out _)) throw new JsonException("Invalid Codex session ID.");
                version = OpenCodeExportImporter.Text(payload, "cli_version", 128);
                created = Timestamp(payload);
                continue;
            }
            if (sessionId is null) throw new JsonException("Codex rollout requires a session_meta header first.");
            if (type == "compacted") throw new JsonException("Compacted Codex history requires explicit branch selection.");
            if (type == "event_msg")
            {
                var eventType = OpenCodeExportImporter.Text(payload, "type", 128);
                if (eventType is "thread_rolled_back" or "undo_completed" or "rollback")
                    throw new JsonException("Rolled-back Codex history requires explicit branch selection.");
                continue; // Events duplicate response messages; never concatenate both representations.
            }
            if (type == "turn_context") continue;
            if (type != "response_item") throw new JsonException("Unsupported Codex rollout record type.");
            var itemType = OpenCodeExportImporter.Text(payload, "type", 128);
            if (itemType != "message") continue; // Tool calls and reasoning remain only in the source snapshot.
            var role = OpenCodeExportImporter.Text(payload, "role", 32);
            if (role is not ("user" or "assistant" or "system" or "developer")) throw new JsonException("Unsupported Codex message role.");
            var id = payload.TryGetProperty("id", out var idValue) && idValue.ValueKind != JsonValueKind.Null
                ? OpenCodeExportImporter.Text(payload, "id", 512) : "line:" + lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!ids.Add(id)) throw new JsonException("Duplicate Codex message ID.");
            var text = new List<string>();
            var attachments = new List<string>();
            foreach (var part in OpenCodeExportImporter.Array(payload, "content", 1000).EnumerateArray())
            {
                var contentType = OpenCodeExportImporter.Text(part, "type", 128);
                if (contentType is "input_text" or "output_text")
                    text.Add(OpenCodeExportImporter.Text(part, "text", 200000, allowEmpty: true));
                else if (contentType == "input_image")
                {
                    _ = OpenCodeExportImporter.Text(part, "image_url", 200000);
                    if (attachments.Count >= 30) throw new JsonException("Too many Codex attachments.");
                    attachments.Add("{\"type\":\"input_image\",\"available\":false}");
                }
                else throw new JsonException("Unsupported Codex message content type.");
            }
            var body = string.Join("\n", text);
            if (body.Length > 200000 || messages.Count >= 10000) throw new JsonException("Oversized Codex conversation.");
            if (body.Length != 0 || attachments.Count != 0) messages.Add(new(id, role, body, at, attachments.ToArray()));
        }
        if (sessionId is null) throw new JsonException("Missing Codex rollout session header.");
        var metadata = JsonSerializer.Serialize(new { format = "codex-rollout-jsonl", observedSchema = "rust-v0.77.0", sourceVersion = version,
            missingIds = "stable original line number", excludedParts = "reasoning,tool calls,duplicate events; retained in source snapshot" });
        yield return new(Provider, sessionId, "Codex session " + sessionId, created, messages, metadata, json);
    }

    private static DateTimeOffset Timestamp(JsonElement element)
    {
        var text = OpenCodeExportImporter.Text(element, "timestamp", 64);
        // Require an explicit offset; local machine timezone must not reinterpret source evidence.
        if (!(text.EndsWith('Z') || (text.Length >= 6 && text[^3] == ':' && text[^6] is '+' or '-'))
            || !DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var at)) throw new JsonException("Invalid Codex timestamp.");
        return at;
    }
}
