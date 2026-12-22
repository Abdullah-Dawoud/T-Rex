using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Memory;

public sealed record ImportedMessage(string Id, string Role, string Text, DateTimeOffset? At, string[]? Attachments = null);
public sealed record ImportedConversation(string Provider, string OriginalId, string Title, DateTimeOffset At,
    IReadOnlyList<ImportedMessage> Messages, string? SourceMetadata = null, string? RawJson = null);
public sealed record ImportedHit(string Id, string Provider, string Title, string Snippet);
public sealed record ImportProgress(int Completed, string SourceId);
public sealed record ProjectSuggestion(string ProjectId, double EvidenceScore, string[] Evidence, bool AutoAssignable);

public interface IConversationImporter
{
    string Provider { get; }
    IEnumerable<ImportedConversation> Parse(string json);
}

public sealed class TrexSessionImporter : IConversationImporter
{
    internal const string Name = "trex";
    public string Provider => Name;
    public IEnumerable<ImportedConversation> Parse(string json)
    {
        var session = JsonSerializer.Deserialize<Session>(json, Json.Options) ?? throw new JsonException("Missing session.");
        if (session.Projectless) throw new ArgumentException("Projectless/personal sessions require a separate import flow.");
        yield return new(Provider, session.Id, session.Title, session.CreatedAt,
            session.Messages.Select(m => new ImportedMessage(m.Id, m.From, m.Text, m.At)).ToList(), session.Project, json);
    }
}

/// <summary>Official conversations.json text export. Active branch only; attachments retain metadata, never fetched.</summary>
public sealed class ChatGptExportImporter : IConversationImporter
{
    public string Provider => "chatgpt";
    public IEnumerable<ImportedConversation> Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Expected conversations.json array.");
        if (document.RootElement.GetArrayLength() > 5000) throw new ArgumentException("Import at most 5,000 conversations per file.");
        foreach (var chat in document.RootElement.EnumerateArray())
        {
            var id = chat.TryGetProperty("id", out var chatId) ? chatId.GetString() : chat.GetProperty("conversation_id").GetString();
            if (string.IsNullOrWhiteSpace(id)) throw new JsonException("Conversation has no source ID.");
            var map = chat.GetProperty("mapping");
            var branch = new List<JsonElement>();
            if (!chat.TryGetProperty("current_node", out var current) || current.ValueKind != JsonValueKind.String)
                throw new JsonException("Conversation has no active branch. Import was not guessed.");
            var cursor = current.GetString();
            var seen = new HashSet<string>();
            while (!string.IsNullOrEmpty(cursor))
            {
                if (!seen.Add(cursor) || seen.Count > 10000) throw new JsonException("Invalid or oversized conversation branch.");
                if (!map.TryGetProperty(cursor, out var node)) throw new JsonException("Conversation branch is missing a node.");
                branch.Add(node);
                cursor = node.TryGetProperty("parent", out var parent) && parent.ValueKind == JsonValueKind.String ? parent.GetString() : null;
            }
            branch.Reverse();
            var messages = new List<ImportedMessage>();
            foreach (var node in branch)
            {
                if (!node.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) continue;
                var content = message.GetProperty("content");
                var parts = content.TryGetProperty("parts", out var value) && value.ValueKind == JsonValueKind.Array
                    ? value.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString() ?? "") : [];
                var attachments = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Object).Select(p => p.GetRawText()).Take(30).ToArray() : [];
                var text = string.Join("\n", parts);
                if (text.Length == 0) continue;
                messages.Add(new(message.GetProperty("id").GetString() ?? "", message.GetProperty("author").GetProperty("role").GetString() ?? "unknown", text,
                    Time(message, "create_time"), attachments));
            }
            yield return new(Provider, id, chat.TryGetProperty("title", out var title) ? title.GetString() ?? "Untitled" : "Untitled", Time(chat, "create_time") ?? DateTimeOffset.UnixEpoch, messages, RawJson: chat.GetRawText());
        }
    }
    private static DateTimeOffset? Time(JsonElement item, string key) => item.TryGetProperty(key, out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetDouble(out var seconds)
        && double.IsFinite(seconds) && seconds is >= 0 and <= 253402300799 ? DateTimeOffset.UnixEpoch.AddSeconds(seconds) : null;
}

public sealed class MemoryIngestion(MemoryStore store)
{
    public static IReadOnlyList<IConversationImporter> Importers { get; } = [new TrexSessionImporter(), new ChatGptExportImporter(), new OpenCodeExportImporter(), new CodexRolloutImporter(), new GeminiSessionImporter(), new ClaudeExportImporter(), new GeminiActivityImporter()];

    public async Task<int> ImportFileAsync(MemoryGrant grant, string provider, string file, string projectRoot,
        IProgress<ImportProgress>? progress = null, CancellationToken token = default)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("Imported source permission denied.");
        var importer = Importers.FirstOrDefault(i => i.Provider == provider) ?? throw new ArgumentException("Unsupported history format.");
        if (new FileInfo(file).Length > 32 * 1024 * 1024) throw new ArgumentException("Export exceeds the 32 MiB safety limit.");
        var count = 0;
        async Task Persist(ImportedConversation conversation)
        {
            token.ThrowIfCancellationRequested();
            if (provider == TrexSessionImporter.Name && !SessionStore.SamePath(conversation.SourceMetadata ?? "", projectRoot)) throw new ArgumentException("Session belongs to another project.");
            var id = await Task.Run(() => Import(grant, conversation), token).ConfigureAwait(false);
            count++;
            progress?.Report(new(count, id));
        }
        if (provider == "chatgpt")
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            await foreach (var chat in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, new JsonSerializerOptions { MaxDepth = 64 }, token))
            {
                token.ThrowIfCancellationRequested();
                if (count >= 5000) throw new ArgumentException("Import at most 5,000 conversations per input.");
                var raw = chat.GetRawText();
                if (raw.Length > 2 * 1024 * 1024) throw new ArgumentException("Conversation exceeds 2 MiB.");
                foreach (var conversation in importer.Parse("[" + raw + "]")) await Persist(conversation).ConfigureAwait(false);
            }
        }
        else
        {
            // Supported single-session formats are bounded; no browser discovery or automatic local history scan.
            var text = await File.ReadAllTextAsync(file, token).ConfigureAwait(false);
            foreach (var conversation in importer.Parse(text)) await Persist(conversation).ConfigureAwait(false);
        }
        return count;
    }

    public async Task<IReadOnlyList<ProjectSuggestion>> ClassifyAsync(ImportedConversation conversation,
        IReadOnlyList<MemoryGrant> authorizedProjects, CancellationToken token = default)
    {
        var text = conversation.Title + "\n" + string.Join('\n', conversation.Messages.Take(30).Select(m => m.Text));
        if (text.Length > 8000) text = text[..8000];
        var results = new List<ProjectSuggestion>();
        foreach (var grant in authorizedProjects.DistinctBy(g => g.ProjectId).Take(50))
        {
            token.ThrowIfCancellationRequested(); grant.DemandRead(MemoryScope.Project);
            var project = store.Projects().FirstOrDefault(p => p.Id == grant.ProjectId);
            if (project is null) continue;
            var evidence = new List<string>(); double score = 0;
            var exact = text.Contains(project.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (exact) { score += 1; evidence.Add("Exact authorized project path."); }
            if (project.Name.Length >= 3 && System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![\p{L}\p{N}_])" + System.Text.RegularExpressions.Regex.Escape(project.Name) + @"(?![\p{L}\p{N}_])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            { score += .3; evidence.Add("Explicit authorized project name."); }
            var related = await store.SearchAdvancedAsync(grant with { ReadGlobal = false }, text[..Math.Min(text.Length, 1000)], MemorySearchMode.Semantic, 3, token).ConfigureAwait(false);
            if (related.EffectiveMode == MemorySearchMode.Semantic && related.Hits.Count > 0)
            { score += Math.Max(0, related.Hits[0].Score) * .3; evidence.Add("Related authorized project memory (similarity is not membership)."); }
            if (score >= .25) results.Add(new(project.Id, Math.Min(score, 1), evidence.ToArray(), exact));
        }
        var multiplePaths = results.Count(r => r.AutoAssignable) != 1;
        // No calibrated thresholds: only an unambiguous exact path can ever qualify for explicit opt-in assignment.
        return results.OrderByDescending(r => r.EvidenceScore).Select(r => r with { AutoAssignable = r.AutoAssignable && !multiplePaths }).ToArray();
    }

    /// <summary>Explicit revised source capture; legacy Import continues refusing changed immutable source IDs.</summary>
    public string ImportRevision(MemoryGrant grant, ImportedConversation conversation)
    {
        grant.DemandWrite(MemoryScope.Project); if (!grant.ReadImports) throw new UnauthorizedAccessException("Imported source permission denied.");
        var canonical = JsonSerializer.Serialize(conversation with { RawJson = null }, Json.Compact);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return Import(grant, conversation with { OriginalId = conversation.OriginalId + "@revision:" + fingerprint,
            SourceMetadata = JsonSerializer.Serialize(new { originalId = conversation.OriginalId, fingerprint, coverage = conversation.SourceMetadata }, Json.Compact) });
    }
    public string Import(MemoryGrant grant, ImportedConversation conversation)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("Imported conversation access denied.");
        if (string.IsNullOrWhiteSpace(conversation.Provider) || string.IsNullOrWhiteSpace(conversation.OriginalId)
            || conversation.Messages.Count > 10000 || conversation.Messages.Any(m => m.Text.Length > 200000)) throw new ArgumentException("Invalid or oversized conversation.");
        var sanitized = conversation with
        {
            Title = Redactor.Redact(conversation.Title), SourceMetadata = Redactor.Redact(conversation.SourceMetadata),
            RawJson = conversation.RawJson is null ? null : Redactor.Redact(conversation.RawJson),
            Messages = conversation.Messages.DistinctBy(m => m.Id).Select(m => m with
            { Text = Redactor.Redact(m.Text), Attachments = m.Attachments?.Select(Redactor.Redact).ToArray() }).ToList(),
        };
        var body = Redactor.Redact(JsonSerializer.Serialize(sanitized, Json.Compact));
        if (body.Length > 2 * 1024 * 1024) throw new ArgumentException("Conversation exceeds 2 MiB. Split the export.");
        var id = SourceId(grant.ProjectId, conversation.Provider, conversation.OriginalId);
        using var c = store.Open();
        using var t = c.BeginTransaction();
        string? Accepted(string source) => MemoryStore.Scalar(c, "SELECT body FROM imports WHERE id=$id AND project=$p", t, ("$id", source), ("$p", grant.ProjectId)) as string;
        // A T-Rex chat an earlier version imported keeps the id it got then, so importing it again still finds it.
        if (conversation.Provider == TrexSessionImporter.Name && SourceId(grant.ProjectId, EarlierNames.Short, conversation.OriginalId) is var earlier && Accepted(earlier) is not null)
            return earlier;
        var accepted = Accepted(id);
        if (accepted is not null && accepted != body)
            throw new InvalidOperationException("Imported source changed. Existing evidence was preserved. Explicit revision selection is not supported; export the revision separately or delete and deliberately replace the source.");
        MemoryStore.Execute(c, "INSERT OR IGNORE INTO imports VALUES($id,$p,$provider,$title,$at,$body)", t,
            ("$id", id), ("$p", grant.ProjectId), ("$provider", Redactor.Redact(conversation.Provider)), ("$title", Redactor.Redact(conversation.Title)),
            ("$at", conversation.At.ToUniversalTime().ToString("O")), ("$body", body));
        var inserted = Convert.ToInt64(MemoryStore.Scalar(c, "SELECT changes()", t)) > 0;
        if (inserted)
        {
            MemoryStore.Execute(c, "INSERT INTO import_fts VALUES($id,$text)", t, ("$id", id), ("$text", MemoryText.Normalize(sanitized.Title + "\n" + string.Join('\n', sanitized.Messages.Select(m => m.Text)))));
            MemoryStore.Event(c, t, grant.ProjectId, "imported", Redactor.Redact(conversation.Title), id);
        }
        t.Commit();
        return id;
    }

    private static string SourceId(string project, string provider, string originalId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(project + "\n" + provider + "\n" + originalId))).ToLowerInvariant();

    public IReadOnlyList<ImportedHit> Search(MemoryGrant grant, string query, int limit = 10)
    {
        if (!grant.ReadImports || !grant.ReadProject) return [];
        using var c = store.Open();
        var match = MemoryStore.Match(query);
        var sql = match.Length > 0
            ? "SELECT imports.id,provider,title,snippet(import_fts,1,'','', ' … ',24) FROM imports JOIN import_fts ON imports.id=import_fts.id WHERE import_fts MATCH $q AND project=$p ORDER BY bm25(import_fts) LIMIT $limit"
            : "SELECT id,provider,title,substr(body,1,600) FROM imports WHERE project=$p ORDER BY at DESC LIMIT $limit";
        using var cmd = MemoryStore.Command(c, sql, null, ("$q", match), ("$p", grant.ProjectId), ("$limit", Math.Clamp(limit, 1, 50)));
        using var reader = cmd.ExecuteReader();
        var result = new List<ImportedHit>();
        while (reader.Read()) result.Add(new(reader.GetString(0), EarlierNames.Provider(reader.GetString(1)), reader.GetString(2), reader.GetString(3)));
        return result;
    }

    public ImportedConversation? Get(MemoryGrant grant, string id)
    {
        if (!grant.ReadImports || !grant.ReadProject) return null;
        using var c = store.Open();
        var body = MemoryStore.Scalar(c, "SELECT body FROM imports WHERE id=$id AND project=$p", null, ("$id", id), ("$p", grant.ProjectId)) as string;
        var conversation = body is null ? null : JsonSerializer.Deserialize<ImportedConversation>(body, Json.Options);
        return conversation is null ? null : conversation with { Provider = EarlierNames.Provider(conversation.Provider) };
    }

    public void Delete(MemoryGrant grant, string id)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("Imported conversation access denied.");
        using var c = store.Open();
        using var t = c.BeginTransaction();
        if (MemoryStore.Scalar(c, "SELECT id FROM imports WHERE id=$id AND project=$p", t, ("$id", id), ("$p", grant.ProjectId)) is null)
            throw new UnauthorizedAccessException("Source unavailable in this project.");
        using var cmd = MemoryStore.Command(c, "SELECT id FROM records WHERE project=$p AND source=$id AND json_extract(body,'$.source.type')='import'", t, ("$id", id), ("$p", grant.ProjectId));
        using var reader = cmd.ExecuteReader();
        var derived = new List<string>();
        while (reader.Read()) derived.Add(reader.GetString(0));
        reader.Close();
        foreach (var record in derived) MemoryStore.DeleteRecord(c, t, record);
        MemoryStore.Execute(c, "DELETE FROM import_fts WHERE id=$id; DELETE FROM imports WHERE id=$id; DELETE FROM events WHERE source=$id", t, ("$id", id));
        t.Commit();
    }

    public string? SuggestProject(ImportedConversation conversation)
        => SuggestProject(conversation, store.Projects());

    internal static string? SuggestProject(ImportedConversation conversation, IReadOnlyList<MemoryProject> projects)
    {
        // Suggestions only: require an explicit, exact path mention; no guessed semantic confidence.
        var text = string.Join('\n', conversation.Messages.Select(m => m.Text));
        var matches = projects.Where(p => MentionsPath(text, p.Path)).ToArray();
        return matches.Length == 1 ? matches[0].Id : null;
    }

    internal static bool MentionsPath(string text, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var offset = 0; offset <= text.Length - path.Length;)
        {
            var index = text.IndexOf(path, offset, comparison);
            if (index < 0) break;
            var end = index + path.Length;
            var left = index == 0 || char.IsWhiteSpace(text[index - 1]) || "\"'`([{<>=:".Contains(text[index - 1]);
            var right = end == text.Length || char.IsWhiteSpace(text[end]) || "\"'`)]}<>/\\".Contains(text[end]);
            if (left && right) return true;
            offset = index + 1;
        }
        return false;
    }
}
