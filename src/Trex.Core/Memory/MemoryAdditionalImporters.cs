using System.Text.Json;
namespace Trex.Core.Memory;

/// <summary>Explicitly selected legacy Gemini CLI ConversationRecord JSON, text-only limited subset.
/// New JSONL event formats are refused, never guessed or resumed.</summary>
public sealed class GeminiSessionImporter : IConversationImporter
{
    public string Provider => "gemini";
    public IEnumerable<ImportedConversation> Parse(string json)
    {
        if (json.Length > 2 * 1024 * 1024) throw new ArgumentException("Gemini session exceeds 2 MiB.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }); var root = doc.RootElement;
        OpenCodeExportImporter.ValidateProperties(root);
        var id = OpenCodeExportImporter.Text(root, "sessionId", 512); var hash = OpenCodeExportImporter.Text(root, "projectHash", 512);
        if (!DateTimeOffset.TryParse(OpenCodeExportImporter.Text(root, "startTime", 128), out var start)) throw new JsonException("Invalid Gemini startTime.");
        var messages = new List<ImportedMessage>(); var ids = new HashSet<string>();
        foreach (var item in OpenCodeExportImporter.Array(root, "messages", 10000).EnumerateArray())
        {
            var role = OpenCodeExportImporter.Text(item, "type", 64);
            if (role is not ("user" or "gemini" or "info" or "error" or "warning")) throw new JsonException("Unsupported Gemini message type; use a supported share export or snapshot.");
            if (role is not ("user" or "gemini")) continue;
            var messageId = OpenCodeExportImporter.Text(item, "id", 512); if (!ids.Add(messageId)) throw new JsonException("Duplicate Gemini message ID.");
            var text = OpenCodeExportImporter.Text(item, "content", 200000, allowEmpty: true);
            if (!DateTimeOffset.TryParse(OpenCodeExportImporter.Text(item, "timestamp", 128), out var at)) throw new JsonException("Invalid Gemini message timestamp.");
            messages.Add(new(messageId, role == "gemini" ? "assistant" : "user", text, at));
        }
        if (messages.Count == 0) throw new JsonException("No supported Gemini transcript text.");
        yield return new(Provider, id, "Gemini session " + id, start, messages,
            JsonSerializer.Serialize(new { format = "gemini-legacy-conversation-record", coverage = "limited text snapshot; tools, reasoning, attachments omitted; completeness unknown", projectHash = hash }));
    }
}

/// <summary>Verified structural subset of a selected Claude consumer conversations.json export.</summary>
public sealed class ClaudeExportImporter : IConversationImporter
{
    public string Provider => "claude";
    public IEnumerable<ImportedConversation> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = doc.RootElement; if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 5000) throw new JsonException("Expected bounded Claude conversations array.");
        OpenCodeExportImporter.ValidateProperties(root);
        foreach (var chat in root.EnumerateArray())
        {
            var id = OpenCodeExportImporter.Text(chat, "uuid", 512);
            var title = OpenCodeExportImporter.Text(chat, "name", 4096, true);
            if (!DateTimeOffset.TryParse(OpenCodeExportImporter.Text(chat, "created_at", 128), out var at)) throw new JsonException("Invalid Claude creation time.");
            var messages = new List<ImportedMessage>(); var ids = new HashSet<string>();
            foreach (var message in OpenCodeExportImporter.Array(chat, "chat_messages", 10000).EnumerateArray())
            {
                var messageId = OpenCodeExportImporter.Text(message, "uuid", 512);
                if (!ids.Add(messageId)) throw new JsonException("Duplicate Claude message ID.");
                var role = OpenCodeExportImporter.Text(message, "sender", 64);
                if (role is not ("human" or "assistant")) throw new JsonException("Unsupported Claude export role.");
                messages.Add(new(messageId, role == "human" ? "user" : "assistant", OpenCodeExportImporter.Text(message, "text", 200000, true), null));
            }
            yield return new(Provider, id, title, at, messages, "Selected Claude consumer text subset; attachments/tool events not imported; no live cloud sync.");
        }
    }
}

/// <summary>Gemini Apps Takeout My Activity JSON subset. Each activity is independent; never invents chats.</summary>
public sealed class GeminiActivityImporter : IConversationImporter
{
    public string Provider => "gemini-apps";
    public IEnumerable<ImportedConversation> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }); var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 5000) throw new JsonException("Expected bounded activity array.");
        OpenCodeExportImporter.ValidateProperties(root);
        foreach (var activity in root.EnumerateArray())
        {
            var title = OpenCodeExportImporter.Text(activity, "title", 4096);
            var time = OpenCodeExportImporter.Text(activity, "time", 128);
            if (!DateTimeOffset.TryParse(time, out var at)) throw new JsonException("Invalid activity timestamp.");
            var products = OpenCodeExportImporter.Array(activity, "products", 20);
            if (!products.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.String && p.GetString() is "Gemini Apps" or "Gemini" or "Bard")) throw new JsonException("This activity is not labeled Gemini Apps.");
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(time + "\n" + title)));
            yield return new(Provider, id, title, at, [new(id, "activity", title, at)], "Independent Gemini Apps activity record; not a reconstructed conversation; responses and attachments may be unavailable.");
        }
    }
}
