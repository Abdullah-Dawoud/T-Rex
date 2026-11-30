using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Trex.Core.Memory;

public enum MemorySearchMode { Lexical, Semantic, Hybrid }
public sealed record MemorySearchResult(MemorySearchMode RequestedMode, MemorySearchMode EffectiveMode,
    IReadOnlyList<MemoryHit> Hits, string? FallbackReason = null, int IndexedCandidates = 0, double InferenceMilliseconds = 0, double LookupMilliseconds = 0);
public sealed record SemanticIndexProgress(int Indexed, int Skipped, bool Complete);

public sealed partial class MemoryStore
{
    public ILocalEmbeddingProvider? EmbeddingProvider { get; set; }
    public string? SemanticUnavailableReason { get; set; }
    public bool ConfigureEmbeddingBundle(string directory)
    {
        try
        {
            var next = new OnnxMemoryEmbedding(directory);
            var previous = EmbeddingProvider;
            EmbeddingProvider = next; SemanticUnavailableReason = null;
            if (previous is IAsyncDisposable old && !ReferenceEquals(old, next))
                Runtime.Background.FireAndLog(async () => await old.DisposeAsync().ConfigureAwait(false), "embedding_provider_dispose");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
            or System.Text.Json.JsonException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or TypeInitializationException or DllNotFoundException)
        { SemanticUnavailableReason = "Local bundle unavailable (" + ex.GetType().Name + "); lexical fallback."; return false; }
    }
    internal static string ContentHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string EmbeddingText(MemoryRecord r) => r.Content + "\n" + string.Join(' ', r.Tags.Where(tag => tag != "pinned")) + "\n" + string.Join(' ', r.Entities);
    private static string ProfileKey(EmbeddingProfile p) => ContentHash(JsonSerializer.Serialize(p, Json.Compact));

    internal static float[] UnitVector(float[] vector, int dimensions)
    {
        if (dimensions is < 1 or > 4096 || vector.Length != dimensions || vector.Any(v => !float.IsFinite(v)))
            throw new InvalidOperationException("Invalid embedding dimensions or values.");
        var norm = Math.Sqrt(vector.Sum(v => (double)v * v));
        if (norm < 1e-12 || !double.IsFinite(norm)) throw new InvalidOperationException("Invalid embedding norm.");
        return vector.Select(v => (float)(v / norm)).ToArray();
    }

    public async Task<SemanticIndexProgress> RebuildSemanticAsync(MemoryGrant grant,
        IProgress<SemanticIndexProgress>? progress = null, CancellationToken token = default)
    {
        grant.DemandWrite(MemoryScope.Project);
        token.ThrowIfCancellationRequested();
        var provider = EmbeddingProvider ?? throw new InvalidOperationException("No local embedding bundle configured.");
        var profile = ProfileKey(provider.Profile);
        var epoch = ProjectEpoch(grant.ProjectId);
        using var job = new FileStream(DatabasePath + ".semantic-" + ContentHash(grant.ProjectId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string generation;
        using (var c = Open())
        {
            generation = Scalar(c, "SELECT id FROM semantic_generations WHERE project=$p AND profile=$profile AND state='building' ORDER BY at DESC LIMIT 1", null,
                ("$p", grant.ProjectId), ("$profile", profile)) as string ?? Guid.NewGuid().ToString("N");
            Execute(c, "INSERT OR IGNORE INTO semantic_generations VALUES($id,$p,$profile,'building',$at)", null,
                ("$id", generation), ("$p", grant.ProjectId), ("$profile", profile), ("$at", DateTimeOffset.UtcNow.ToString("O")));
        }
        var indexed = 0; var skipped = 0; long cursor = 0;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var page = new List<(long Row, MemoryRecord Record)>();
                using (var c = Open())
                using (var cmd = Command(c, "SELECT rowid,body FROM records WHERE rowid>$cursor AND " + Access + " AND status IN (0,1,4) AND (expires IS NULL OR expires>$now) ORDER BY rowid LIMIT 128", null,
                    [.. AccessArgs(grant), ("$cursor", cursor), ("$now", DateTimeOffset.UtcNow.ToString("O"))]))
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) page.Add((reader.GetInt64(0), JsonSerializer.Deserialize<MemoryRecord>(reader.GetString(1), Json.Options)!));
                if (page.Count == 0) break;
                foreach (var (row, record) in page)
                {
                    token.ThrowIfCancellationRequested(); cursor = row;
                    var text = EmbeddingText(record); var hash = ContentHash(text);
                    byte[]? bytes;
                    using (var cache = Open()) bytes = Scalar(cache, "SELECT vector FROM semantic_vectors WHERE source=$id AND profile=$profile AND hash=$hash AND dimensions=$dim LIMIT 1", null,
                        ("$id", record.Id), ("$profile", profile), ("$hash", hash), ("$dim", provider.Profile.Dimensions)) as byte[];
                    if (bytes is null)
                    {
                        var vector = UnitVector(await provider.EmbedAsync(text, false, token).ConfigureAwait(false), provider.Profile.Dimensions);
                        bytes = new byte[vector.Length * sizeof(float)]; Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
                    }
                    if (bytes.Length != provider.Profile.Dimensions * 4) throw new InvalidOperationException("Incompatible cached vector.");
                    using var c = Open(); using var t = c.BeginTransaction();
                    if (ProjectEpoch(c, t, grant.ProjectId) != epoch) throw new OperationCanceledException("Project memory was deleted during indexing.");
                    var current = Get(c, t, grant, record.Id);
                    if (current is null || ContentHash(EmbeddingText(current)) != hash || current.Status is MemoryStatus.Archived or MemoryStatus.Superseded or MemoryStatus.Historical)
                    { skipped++; t.Commit(); continue; }
                    Execute(c, "INSERT OR REPLACE INTO semantic_vectors VALUES($p,$source,$generation,$profile,$hash,$dimensions,$vector,$at)", t,
                        ("$p", record.ProjectId), ("$source", record.Id), ("$generation", generation), ("$profile", profile), ("$hash", hash),
                        ("$dimensions", provider.Profile.Dimensions), ("$vector", bytes), ("$at", DateTimeOffset.UtcNow.ToString("O")));
                    Execute(c, "INSERT INTO memory_jobs VALUES($id,$p,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body", t,
                        ("$id", generation), ("$p", grant.ProjectId), ("$body", JsonSerializer.Serialize(new { operation = "semantic-index", indexed = indexed + 1, state = "running", epoch }, Json.Compact)));
                    t.Commit(); indexed++; progress?.Report(new(indexed, skipped, false));
                }
            }
            token.ThrowIfCancellationRequested();
            using (var c = Open())
            using (var t = c.BeginTransaction())
            {
                if (ProjectEpoch(c, t, grant.ProjectId) != epoch) throw new OperationCanceledException("Project memory was deleted during indexing.");
                Execute(c, "DELETE FROM semantic_generations WHERE project=$p AND profile=$profile AND id<>$id; UPDATE semantic_generations SET state='active' WHERE id=$id", t,
                    ("$p", grant.ProjectId), ("$profile", profile), ("$id", generation));
                Execute(c, "DELETE FROM memory_jobs WHERE id=$id", t, ("$id", generation));
                t.Commit();
            }
            var result = new SemanticIndexProgress(indexed, skipped, true); progress?.Report(result); return result;
        }
        catch (OperationCanceledException) { throw; } // Keep bounded committed chunks; a retry verifies hashes and resumes.
        catch
        {
            using var c = Open(); Execute(c, "DELETE FROM semantic_generations WHERE id=$id", null, ("$id", generation));
            throw;
        }
    }

    public async Task<MemorySearchResult> SearchAdvancedAsync(MemoryGrant grant, string query,
        MemorySearchMode mode = MemorySearchMode.Hybrid, int limit = 12, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        limit = Math.Clamp(limit, 1, 100);
        if (query.Length > 1000) query = query[..1000];
        var lexical = Search(grant, query, mode == MemorySearchMode.Lexical ? limit : 100);
        var inferenceStarted = false;
        MemorySearchResult Fallback(string reason) => new(mode, MemorySearchMode.Lexical,
            inferenceStarted ? Search(grant, query, limit) : lexical.Take(limit).ToArray(), reason);
        if (mode == MemorySearchMode.Lexical) return new(mode, mode, lexical);
        if (string.IsNullOrWhiteSpace(query)) return Fallback("Recent lexical records; enter a query for semantic relevance.");
        var provider = EmbeddingProvider;
        if (provider is null) return Fallback(SemanticUnavailableReason ?? "Local embeddings unavailable; lexical fallback.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var timer = Stopwatch.StartNew();
            inferenceStarted = true; // An awaited provider may outlive deletion/supersession; fallback must refresh authorization/state.
            var vector = UnitVector(await provider.EmbedAsync(query, true, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false), provider.Profile.Dimensions);
            var inference = timer.Elapsed.TotalMilliseconds; timer.Restart();
            var candidates = new PriorityQueue<MemoryHit, double>(); var count = 0;
            using var c = Open();
            using var cmd = Command(c, """
                SELECT r.body,v.vector,v.hash,v.dimensions FROM records r JOIN semantic_vectors v ON v.source=r.id
                JOIN semantic_generations g ON g.id=v.generation
                WHERE g.state='active' AND g.project=$p AND v.profile=$profile
                AND ((r.scope=0 AND r.project=$p AND $read=1) OR (r.scope=1 AND $global=1))
                AND ((json_extract(r.body,'$.source.type') NOT IN ('import','snapshot') AND r.source NOT LIKE 'snapshot:%') OR $imports=1)
                AND (COALESCE(json_extract(r.body,'$.requires_global_context'),0)=0 OR $global=1)
                AND r.status IN (0,1,4) AND (r.expires IS NULL OR r.expires>$now)
                """, null, [.. AccessArgs(grant), ("$profile", ProfileKey(provider.Profile)), ("$now", DateTimeOffset.UtcNow.ToString("O"))]);
            using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                timeout.Token.ThrowIfCancellationRequested();
                var record = JsonSerializer.Deserialize<MemoryRecord>(reader.GetString(0), Json.Options)!;
                if (ContentHash(EmbeddingText(record)) != reader.GetString(2)) continue;
                var bytes = (byte[])reader.GetValue(1);
                if (reader.GetInt32(3) != vector.Length || bytes.Length != vector.Length * 4) throw new InvalidOperationException("Incompatible semantic index.");
                var values = new float[vector.Length]; Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
                if (values.Any(v => !float.IsFinite(v))) throw new InvalidOperationException("Corrupt semantic index.");
                double score = 0; for (var i = 0; i < vector.Length; i++) score += vector[i] * values[i];
                count++;
                if (score < 0.25) continue;
                var hit = new MemoryHit(record, score, $"Local semantic cosine {score:F3}; authorized source; relevance is not verified truth.");
                candidates.Enqueue(hit, score); if (candidates.Count > 100) candidates.Dequeue();
            }
            if (count == 0) return Fallback("No compatible semantic entries; lexical fallback. Rebuild the local index.");
            var semantic = candidates.UnorderedItems.Select(x => x.Element).OrderByDescending(x => x.Score).ToArray();
            IEnumerable<MemoryHit> hits = semantic;
            if (mode == MemorySearchMode.Hybrid)
            {
                var fused = new Dictionary<string, MemoryHit>();
                void Add(IEnumerable<MemoryHit> list, string channel)
                {
                    var rank = 0;
                    foreach (var hit in list)
                    {
                        // Fixed using the frozen tuning partition; semantic ranking must survive keyword-only distractors.
                        var score = (channel == "lexical" ? 0.05 : 1.0) / (60 + ++rank);
                        fused[hit.Record.Id] = fused.TryGetValue(hit.Record.Id, out var old)
                            ? old with { Score = old.Score + score, Reason = old.Reason + "; " + channel + " rank " + rank }
                            : hit with { Score = score, Reason = channel + " rank " + rank + "; scoped weighted reciprocal rank fusion (60; lexical .05, semantic 1)." };
                    }
                }
                Add(lexical, "lexical"); Add(semantic, "semantic"); hits = fused.Values;
            }
            // Recheck authorization/current state using this operation's connection, not up to 200 new connections.
            var ordered = hits.Select(h => Get(c, null, grant, h.Record.Id) is { } current ? h with { Record = current } : null)
                .Where(h => h is not null && h.Record.Status is MemoryStatus.Current or MemoryStatus.NeedsVerification or MemoryStatus.Temporary
                    && (h.Record.ExpiresAt is null || h.Record.ExpiresAt > DateTimeOffset.UtcNow)).Select(h => h!)
                .OrderByDescending(h => h.Record.Status == MemoryStatus.Current)
                .ThenByDescending(h => h.Score).ThenByDescending(h => h.Record.UpdatedAt).Take(limit).ToArray();
            return new(mode, mode, ordered, null, count, inference, timer.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Fallback("Semantic deadline exceeded; lexical fallback."); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or SqliteException or TypeInitializationException or DllNotFoundException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        { return Fallback("Local semantic component unavailable (" + ex.GetType().Name + "); lexical fallback."); }
    }
}
