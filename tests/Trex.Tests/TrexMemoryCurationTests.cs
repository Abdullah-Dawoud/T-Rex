using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class TrexMemoryCurationTests
{
    [Fact]
    public async Task Pin_and_unpin_preserve_indexed_semantic_retrieval_without_rebuilding()
    {
        using var box = new Sandbox();
        var embeddings = new PinVectors();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db")) { EmbeddingProvider = embeddings };
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var target = store.Record(grant, new() { Content = "target retry convention", Source = new("user", "review", "User") });
        store.Record(grant, new() { Content = "unrelated drawing convention", Source = new("user", "other", "User") });
        await store.RebuildSemanticAsync(grant);
        await AssertRetrievable();
        store.SetPinned(grant, target.Id, true);
        await AssertRetrievable();
        store.SetPinned(grant, target.Id, false);
        await AssertRetrievable();
        Assert.Equal(2, embeddings.DocumentCalls);

        async Task AssertRetrievable()
        {
            var result = await store.SearchAdvancedAsync(grant, "paraphrased recovery approach", MemorySearchMode.Semantic);
            Assert.Equal(MemorySearchMode.Semantic, result.EffectiveMode);
            Assert.Contains(result.Hits, hit => hit.Record.Id == target.Id);
        }
    }

    private sealed class PinVectors : ILocalEmbeddingProvider
    {
        public int DocumentCalls { get; private set; }
        public EmbeddingProfile Profile => new("pin-regression", "1", 2, "fixed-local-fixture");
        public Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default)
        {
            if (!query) DocumentCalls++;
            return Task.FromResult(query || text.StartsWith("target", StringComparison.Ordinal) ? new float[] { 1, 0 } : new float[] { 0, 1 });
        }
    }

    [Fact]
    public async Task Pin_retains_provenance_and_authority_and_archive_restore_requires_review()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var item = store.Record(grant, new() { Content = "local retry convention", Source = new("user", "review", "User") });
        item = store.Verify(grant, item.Id, box.Project);
        store.SetPinned(grant, item.Id, true);
        var pinned = store.Get(grant, item.Id)!;
        Assert.Contains("pinned", pinned.Tags); Assert.Equal(item.Source, pinned.Source);
        Assert.Equal(item.Status, pinned.Status); Assert.Equal(item.UpdatedAt, pinned.UpdatedAt);
        store.Archive(grant, item.Id);
        Assert.DoesNotContain((await new MemoryContextEngine(store).BuildAsync(grant, "retry", box.Project)).Items, hit => hit.Record.Id == item.Id);
        store.RestoreArchived(grant, item.Id);
        var restored = store.Get(grant, item.Id)!;
        Assert.Equal(MemoryStatus.NeedsVerification, restored.Status); Assert.Null(restored.LastVerifiedAt);
        Assert.Contains("pinned", restored.Tags); Assert.Equal(item.Source, restored.Source);
        var narrow = grant with { WriteProject = false };
        Assert.Throws<UnauthorizedAccessException>(() => store.SetPinned(narrow, item.Id, false));
        Assert.Throws<UnauthorizedAccessException>(() => store.RestoreArchived(narrow, item.Id));
        var foreign = new MemoryGrant(store.Project(Path.Combine(box.Root, "foreign")).Id, true, true);
        Assert.Throws<UnauthorizedAccessException>(() => store.SetPinned(foreign, item.Id, false));
        Assert.Throws<UnauthorizedAccessException>(() => store.RestoreArchived(foreign, item.Id));
    }
}
