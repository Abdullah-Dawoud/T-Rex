using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemorySemanticTests
{
    [Fact]
    public void Arabic_prose_normalization_applies_to_imports_and_activity_after_rebuild()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        new MemoryIngestion(store).Import(grant, new("test", "arabic", "إيداع", DateTimeOffset.UnixEpoch, [new("m", "user", "إيداع مُستخلص", null)]));
        store.RecordActivity(grant, new() { Agent = "test", Task = "إيداع مُستخلص" });
        Assert.Single(new MemoryIngestion(store).Search(grant, "ايداع"));
        Assert.Single(store.Activities(grant, "ايداع"));
        store.RebuildIndexes();
        Assert.Single(new MemoryIngestion(store).Search(grant, "ايداع"));
        Assert.Single(store.Activities(grant, "ايداع"));
    }
    private sealed class RankedVectors : ILocalEmbeddingProvider
    {
        public EmbeddingProfile Profile => new("rank", "1", 2, "rank");
        public Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default)
            => Task.FromResult(query || text.StartsWith("target", StringComparison.Ordinal) ? new float[] { 1, 0 } : new float[] { .3f, .95f });
    }

    [Fact]
    public async Task Hybrid_keeps_semantic_top_match_in_context_despite_keyword_only_distractors()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db")) { EmbeddingProvider = new RankedVectors() };
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var target = store.Record(grant, new() { Content = "target paraphrase", Source = new("user", "s", "s") });
        for (var i = 0; i < 8; i++) store.Record(grant, new() { Content = "payment unrelated " + i, Source = new("user", "s", "s") });
        await store.RebuildSemanticAsync(grant);
        Assert.Contains((await store.SearchAdvancedAsync(grant, "payment", MemorySearchMode.Hybrid, 5)).Hits, h => h.Record.Id == target.Id);
    }
    private sealed class Vectors : ILocalEmbeddingProvider
    {
        public int Calls { get; private set; }
        public EmbeddingProfile Profile => new("test", "1", 3, "fixed-test-profile");
        public Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default)
        { token.ThrowIfCancellationRequested(); Calls++; return Task.FromResult(text.Contains("other") ? new float[] { 0, 1, 0 } : new float[] { 1, 0, 0 }); }
    }

    [Fact]
    public async Task Incremental_semantic_rebuild_reuses_unchanged_vectors()
    {
        using var box = new Sandbox(); var provider = new Vectors();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db")) { EmbeddingProvider = provider };
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "stable decision", Source = new("user", "s", "s") });
        await store.RebuildSemanticAsync(grant); await store.RebuildSemanticAsync(grant);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Semantic_candidates_are_scoped_and_historical_records_cannot_return()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db")) { EmbeddingProvider = new Vectors() };
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        var old = store.Record(a, new() { Content = "first decision", Source = new("user", "s", "s") });
        store.Record(b, new() { Content = "foreign decision", Source = new("user", "s", "s") });
        await store.RebuildSemanticAsync(a);
        await store.RebuildSemanticAsync(b);
        var result = await store.SearchAdvancedAsync(a, "unrelated wording", MemorySearchMode.Semantic);
        Assert.Single(result.Hits); Assert.Equal(old.Id, result.Hits[0].Record.Id);
        store.Supersede(a, old.Id, new() { Content = "new decision", Source = new("user", "s", "s") });
        Assert.DoesNotContain((await store.SearchAdvancedAsync(a, "first", MemorySearchMode.Hybrid)).Hits, h => h.Record.Id == old.Id);
    }

    [Fact]
    public async Task Missing_model_falls_back_and_normalization_preserves_canonical_text()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var saved = store.Record(grant, new() { Content = "مُشْكِلَة إيداع Treasury.CreateEntry", Source = new("user", "s", "s") });
        var result = await store.SearchAdvancedAsync(grant, "مشكلة ايداع", MemorySearchMode.Hybrid);
        Assert.Equal(MemorySearchMode.Lexical, result.EffectiveMode);
        Assert.NotNull(result.FallbackReason); Assert.Single(result.Hits);
        Assert.Equal(saved.Content, store.Get(grant, saved.Id)!.Content);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SearchAdvancedAsync(grant, "x", MemorySearchMode.Hybrid, token: new CancellationToken(true)));
    }
}
