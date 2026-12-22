using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Trex.Core.Memory;

public sealed record ImportReviewItem(ImportedConversation Conversation, string? SuggestedProject);
public sealed record ImportReview(string File, string Fingerprint, string Provider, IReadOnlyList<ImportReviewItem> Conversations);
public sealed record ImportReviewResult(int Imported, int LeftOut, int Candidates);

/// <summary>Explicitly selected history only. Preview never writes; uncertain project matches remain unassigned.</summary>
public static class MemoryImportReview
{
    public const int MaxBytes = 32 * 1024 * 1024;

    public static string Detect(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Object
                && root[0].TryGetProperty("mapping", out _) && root[0].TryGetProperty("current_node", out _)) return "chatgpt";
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Object)
            {
                if (root[0].TryGetProperty("uuid", out _) && root[0].TryGetProperty("chat_messages", out _)) return "claude";
                if (root[0].TryGetProperty("products", out _) && root[0].TryGetProperty("time", out _)) return "gemini-apps";
            }
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("sessionId", out _) && root.TryGetProperty("projectHash", out _) && root.TryGetProperty("messages", out _)) return "gemini";
                if (root.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("id", out _) && root.TryGetProperty("messages", out _)) return "opencode";
                if (root.TryGetProperty("project", out _) && root.TryGetProperty("messages", out _) && root.TryGetProperty("id", out _)) return TrexSessionImporter.Name;
            }
        }
        catch (JsonException) { /* A documented Codex export is JSONL rather than one JSON value. */ }
        var first = text.Split('\n', 2)[0].Trim();
        try
        {
            using var line = JsonDocument.Parse(first);
            if (line.RootElement.ValueKind == JsonValueKind.Object && line.RootElement.TryGetProperty("type", out var type)
                && type.GetString() == "session_meta" && line.RootElement.TryGetProperty("payload", out _)) return "codex";
        }
        catch (JsonException) { }
        throw new ArgumentException("This format is not supported. Choose ChatGPT conversations.json, a Codex rollout, an OpenCode session export, or a T-Rex session. Claude consumer text arrays, legacy Gemini session JSON and Gemini Apps activity JSON subsets are supported; other versions need a structured snapshot.");
    }

    private static async Task<byte[]> ReadAsync(string file, CancellationToken token)
    {
        MemorySelectedFiles.DemandRegular(file);
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (stream.Length > MaxBytes) throw new ArgumentException("Export exceeds 32 MiB. Split the export first.");
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1) throw new IOException("The export changed while it was being read. Choose it again.");
        return bytes;
    }

    public static async Task<ImportReview> PreviewAsync(string file, MemoryStore store, CancellationToken token = default)
    {
        var bytes = await ReadAsync(file, token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'); var provider = Detect(text);
            var importer = MemoryIngestion.Importers.Single(i => i.Provider == provider);
            var ingestion = new MemoryIngestion(store); var items = new List<ImportReviewItem>();
            foreach (var conversation in importer.Parse(text))
            {
                token.ThrowIfCancellationRequested();
                if (items.Count >= 5000 || conversation.Messages.Count > 10000 || JsonSerializer.Serialize(conversation, Json.Compact).Length > 2 * 1024 * 1024)
                    throw new ArgumentException("Export exceeds the conversation limits. Split it first.");
                items.Add(new(conversation, ingestion.SuggestProject(conversation)));
            }
            if (items.Count == 0) throw new ArgumentException("This export contains no supported conversations.");
            return new ImportReview(Path.GetFullPath(file), Convert.ToHexString(SHA256.HashData(bytes)), provider, items.AsReadOnly());
        }, token).ConfigureAwait(false);
    }

    public static async Task<ImportReviewResult> ImportAsync(ImportReview review, MemoryStore store, MemoryGrant grant, bool onlySuggested,
        IProgress<ImportProgress>? progress = null, CancellationToken token = default, bool retainRaw = false)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("History permission is required.");
        // Re-parse the exact selected bytes after confirmation; never trust caller-mutated preview objects.
        var fresh = await PreviewAsync(review.File, store, token).ConfigureAwait(false);
        if (fresh.Fingerprint != review.Fingerprint) throw new InvalidOperationException("The file changed after preview. Choose it again before importing.");
        return await Task.Run(() =>
        {
            var imported = 0; var leftOut = 0; var candidates = 0;
            var ingestion = new MemoryIngestion(store); var intelligence = new MemoryIntelligence(store);
            foreach (var item in fresh.Conversations)
            {
                token.ThrowIfCancellationRequested();
                if (onlySuggested && item.SuggestedProject != grant.ProjectId) { leftOut++; continue; }
                var id = ingestion.Import(grant, retainRaw ? item.Conversation : item.Conversation with { RawJson = null });
                candidates += intelligence.Extract(grant, id).Count;
                imported++; progress?.Report(new(imported, id));
            }
            // Imports from different tools about the same project become one oldest-to-newest history.
            if (imported > 0) UnifiedTimelineMemory.Refresh(store, grant);
            return new ImportReviewResult(imported, leftOut, candidates);
        }, token).ConfigureAwait(false);
    }
}
