using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Runtime;
using Microsoft.Data.Sqlite;

namespace Trex.Core.Memory;

public sealed record KnowledgeCandidate(string Id, string Source, string MessageId, string Content, MemoryKind Kind, string State);
public sealed record MemoryAdvisory(string Kind, MemoryRecord A, MemoryRecord B, double Similarity, string Reason);

/// <summary>Bounded local suggestions. Imported text and similarity never establish truth or authorize promotion.</summary>
public sealed class MemoryIntelligence(MemoryStore store)
{
    private const int CandidateLimit = 100;
    private static readonly Regex Lines = new(@"[^\r\n]+", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly (MemoryKind Kind, Regex Marker)[] Markers =
    [
        (MemoryKind.Decision, Marker(@"decision\s*:|we decided\b|decided to\b|قرار\s*:|قررنا\b|اتفقنا\b")),
        (MemoryKind.DeveloperPreference, Marker(@"preference\s*:|i prefer\b|we prefer\b|افضل\s|نفضل\s|تفضيل\s*:")),
        (MemoryKind.BugLesson, Marker(@"lesson\s*:|lesson learned\s*:|learned that\b|الدرس المستفاد\s*:|تعلمنا\b")),
        (MemoryKind.TaskState, Marker(@"todo\s*:|task\s*:|remaining\s*:|مطلوب\s*:|مهمة\s*:|متبقي\s*:")),
    ];

    private static Regex Marker(string alternatives) => new(@"^(?:[-*]\s*)?(?:" + alternatives + ")",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public IReadOnlyList<KnowledgeCandidate> Extract(MemoryGrant grant, string importId)
    {
        DemandImports(grant, write: true);
        using var c = store.Open(); using var t = c.BeginTransaction();
        var body = MemoryStore.Scalar(c, "SELECT body FROM imports WHERE id=$id AND project=$p", t,
            ("$id", importId), ("$p", grant.ProjectId)) as string
            ?? throw new UnauthorizedAccessException("Imported source unavailable in this project.");
        var conversation = JsonSerializer.Deserialize<ImportedConversation>(body, Json.Options)
            ?? throw new InvalidOperationException("Imported source snapshot is invalid.");
        var proposed = 0;
        foreach (var message in conversation.Messages.Take(10000))
        {
            if (string.IsNullOrWhiteSpace(message.Id) || message.Id.Length > 256) continue;
            var lineNumber = 0;
            foreach (Match line in Lines.Matches(message.Text))
            {
                lineNumber++;
                if (proposed >= CandidateLimit) break;
                var content = line.Value.Trim();
                if (content.Length is < 8 or > 2000) continue;
                var normalized = MemoryText.Normalize(content);
                var marker = Markers.FirstOrDefault(item => item.Marker.IsMatch(normalized));
                if (marker.Marker is null) continue;
                var fingerprint = grant.ProjectId + "\n" + importId + "\n" + message.Id + "\n"
                    + lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" + content;
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant();
                var candidate = new KnowledgeCandidate(id, importId, message.Id, content, marker.Kind, "pending");
                MemoryStore.Execute(c, "INSERT OR IGNORE INTO knowledge_candidates VALUES($id,$p,$source,'pending',$body)", t,
                    ("$id", id), ("$p", grant.ProjectId), ("$source", importId), ("$body", JsonSerializer.Serialize(candidate, Json.Compact)));
                proposed++;
            }
            if (proposed >= CandidateLimit) break;
        }
        var result = Read(c, t, grant, importId);
        t.Commit();
        return result;
    }

    public IReadOnlyList<KnowledgeCandidate> Candidates(MemoryGrant grant)
    {
        if (!grant.ReadProject || !grant.ReadImports || string.IsNullOrEmpty(grant.ProjectId)) return [];
        using var c = store.Open();
        return Read(c, null, grant, null);
    }

    private static IReadOnlyList<KnowledgeCandidate> Read(SqliteConnection c, SqliteTransaction? t, MemoryGrant grant, string? source)
    {
        using var command = MemoryStore.Command(c, """
            SELECT k.id,k.source,k.state,k.body FROM knowledge_candidates k JOIN imports i ON i.id=k.source
            WHERE k.project=$p AND i.project=$p AND ($source IS NULL OR k.source=$source)
            ORDER BY k.rowid LIMIT 100
            """, t, ("$p", grant.ProjectId), ("$source", source));
        using var reader = command.ExecuteReader();
        var result = new List<KnowledgeCandidate>();
        while (reader.Read())
        {
            var candidate = JsonSerializer.Deserialize<KnowledgeCandidate>(reader.GetString(3), Json.Options);
            if (candidate is null) continue;
            // Columns authorize identity and state; a JSON payload cannot change its destination.
            result.Add(candidate with { Id = reader.GetString(0), Source = reader.GetString(1), State = reader.GetString(2) });
        }
        return result;
    }

    public MemoryRecord? Review(MemoryGrant grant, string candidateId, bool accept)
    {
        DemandImports(grant, write: true);
        using var c = store.Open(); using var t = c.BeginTransaction();
        using var command = MemoryStore.Command(c, """
            SELECT k.source,k.state,k.body FROM knowledge_candidates k JOIN imports i ON i.id=k.source
            WHERE k.id=$id AND k.project=$p AND i.project=$p
            """, t, ("$id", candidateId), ("$p", grant.ProjectId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new UnauthorizedAccessException("Candidate unavailable in this project.");
        var source = reader.GetString(0); var state = reader.GetString(1);
        var candidate = JsonSerializer.Deserialize<KnowledgeCandidate>(reader.GetString(2), Json.Options)
            ?? throw new InvalidOperationException("Candidate snapshot is invalid.");
        reader.Close();
        var target = accept ? "accepted" : "rejected";
        if (state != "pending" && state != target) throw new InvalidOperationException("Candidate already has a different review outcome.");
        MemoryRecord? record = null;
        if (accept)
        {
            var existing = MemoryStore.Scalar(c, """
                SELECT body FROM records WHERE project=$p AND scope=0 AND source=$source
                AND json_extract(body,'$.source.type')='import' AND json_extract(body,'$.source.hash')=$candidate LIMIT 1
                """, t, ("$p", grant.ProjectId), ("$source", source), ("$candidate", candidateId)) as string;
            if (existing is not null) record = JsonSerializer.Deserialize<MemoryRecord>(existing, Json.Options);
            else
            {
                if (state == "accepted") throw new InvalidOperationException("Accepted memory was removed. Re-extraction does not silently recreate it.");
                if (candidate.Id != candidateId || candidate.Source != source || !Enum.IsDefined(candidate.Kind)
                    || string.IsNullOrWhiteSpace(candidate.Content) || candidate.Content.Length > 2000
                    || candidate.MessageId.Length > 256 || Redactor.Redact(candidate.Content) != candidate.Content)
                    throw new InvalidOperationException("Candidate contains invalid or unsafe source data.");
                record = new MemoryRecord
                {
                    ProjectId = grant.ProjectId, Scope = MemoryScope.Project, Kind = candidate.Kind, Content = candidate.Content,
                    Source = new("import", source, "Reviewed candidate from message " + candidate.MessageId, candidateId),
                    Status = MemoryStatus.NeedsVerification, Confidence = 0.25,
                    ExpiresAt = candidate.Kind == MemoryKind.TaskState ? DateTimeOffset.UtcNow.AddDays(7) : null,
                };
                MemoryStore.SaveRecord(c, t, record);
                MemoryStore.Event(c, t, grant.ProjectId, "candidate-accepted", "Imported candidate accepted; current-source verification remains required.", record.Id);
            }
        }
        if (state == "pending")
        {
            var reviewed = candidate with { State = target };
            MemoryStore.Execute(c, "UPDATE knowledge_candidates SET state=$state,body=$body WHERE id=$id AND project=$p AND state='pending'", t,
                ("$state", target), ("$body", JsonSerializer.Serialize(reviewed, Json.Compact)), ("$id", candidateId), ("$p", grant.ProjectId));
        }
        t.Commit();
        return record;
    }

    public async Task<IReadOnlyList<MemoryAdvisory>> RelatedAsync(MemoryGrant grant, string recordId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var source = store.Get(grant, recordId) ?? throw new UnauthorizedAccessException("Memory unavailable in this scope.");
        var scoped = source.Scope == MemoryScope.Project ? grant with { ReadGlobal = false } : grant with { ReadProject = false };
        var search = await store.SearchAdvancedAsync(scoped, source.Content, MemorySearchMode.Semantic, 100, token).ConfigureAwait(false);
        var semantic = search.EffectiveMode == MemorySearchMode.Semantic;
        var result = new List<MemoryAdvisory>();
        foreach (var hit in search.Hits)
        {
            token.ThrowIfCancellationRequested();
            if (hit.Record.Id == source.Id || hit.Record.Kind != source.Kind || hit.Record.Scope != source.Scope) continue;
            var conflict = OpposingConstraints(source.Content, hit.Record.Content);
            var equal = MemoryText.Normalize(source.Content) == MemoryText.Normalize(hit.Record.Content);
            if (conflict is null && !equal && (!semantic || hit.Score < 0.92)) continue;
            var evidence = semantic ? "Cosine similarity supports relevance only." : "Lexical fallback; semantic similarity unavailable (0 is unmeasured).";
            result.Add(new(conflict is not null ? "possible-conflict" : "possible-duplicate", source, hit.Record,
                semantic ? Math.Clamp(hit.Score, -1, 1) : 0,
                (conflict ?? (equal ? "Matching normalized statement." : "Similar statements may duplicate evidence."))
                + " " + evidence + " Advisory only; inspect current sources before resolving or superseding."));
            if (result.Count >= 20) break;
        }
        return result;
    }

    private static string? OpposingConstraints(string a, string b)
    {
        a = MemoryText.Normalize(a); b = MemoryText.Normalize(b);
        if (RedisPolarity(a) * RedisPolarity(b) == -1) return "Explicit opposing Redis usage constraints.";
        if (SsrPolarity(a) * SsrPolarity(b) == -1) return "Explicit opposing SSR/client-only rendering constraints.";
        return null;
    }

    private static int RedisPolarity(string text)
    {
        if (ContainsAny(text, "avoid redis", "do not use redis", "do not introduce redis", "don't use redis", "never use redis", "without redis", "redis is forbidden",
            "بلاش redis", "بدون redis", "ممنوع redis", "لا تستخدم redis", "مش هنستخدم redis", "عدم استخدام redis")) return -1;
        return ContainsAny(text, "use redis", "require redis", "redis required", "redis is required", "نستخدم redis", "استخدم redis", "هنستخدم redis") ? 1 : 0;
    }

    private static int SsrPolarity(string text)
    {
        if (ContainsAny(text, "client-only", "client only", "browser-only", "browser only", "avoid ssr", "do not use ssr", "without ssr", "بدون ssr", "بلاش ssr")) return -1;
        return ContainsAny(text, "use ssr", "require ssr", "ssr required", "use server-side rendering", "نستخدم ssr", "استخدم ssr") ? 1 : 0;
    }

    private static bool ContainsAny(string text, params string[] phrases) => phrases.Any(text.Contains);

    private static void DemandImports(MemoryGrant grant, bool write)
    {
        grant.DemandRead(MemoryScope.Project);
        if (write) grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("Imported source permission denied.");
    }
}
