using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryIntelligenceTests
{
    [Theory]
    [InlineData("Redis is required.", "Do not introduce Redis.")]
    [InlineData("Use server-side rendering for dashboard.", "Dashboard must remain client-only.")]
    public async Task Explicit_opposing_constraints_are_advisory_even_without_shared_polarity_words(string first, string second)
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var a = store.Record(grant, new() { Content = first, Kind = MemoryKind.Decision, Source = new("user", "one", "one") });
        store.Record(grant, new() { Content = second, Kind = MemoryKind.Decision, Source = new("user", "two", "two") });
        Assert.Contains(await new MemoryIntelligence(store).RelatedAsync(grant, a.Id), result => result.Kind == "possible-conflict");
    }
    private static string Import(MemoryStore store, MemoryGrant grant, params string[] messages) =>
        new MemoryIngestion(store).Import(grant, new("fixture", "conversation", "Evidence", DateTimeOffset.UtcNow,
            messages.Select((text, index) => new ImportedMessage("m" + index, "user", text, null)).ToArray()));

    [Fact]
    public void Extraction_is_explicit_bounded_idempotent_and_does_not_promote_history()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var source = Import(store, grant, "Decision: use local SQLite.", "قرار: نستخدم cache محلي", "Hello, what happened?");
        var intelligence = new MemoryIntelligence(store);
        var first = intelligence.Extract(grant, source);
        Assert.Equal(2, first.Count);
        Assert.All(first, candidate => { Assert.Equal(source, candidate.Source); Assert.Equal("pending", candidate.State); });
        Assert.Equal("m0", first[0].MessageId);
        Assert.Equal(MemoryKind.Decision, first[0].Kind);
        Assert.Equal(first.Select(x => x.Id), intelligence.Extract(grant, source).Select(x => x.Id));
        Assert.Equal(2, intelligence.Candidates(grant).Count);
        Assert.Empty(store.Search(grant, "SQLite"));
    }

    [Theory]
    [InlineData("Preference: keep dark theme", MemoryKind.DeveloperPreference)]
    [InlineData("Lesson: cancel stale jobs", MemoryKind.BugLesson)]
    [InlineData("TODO: check migrations", MemoryKind.TaskState)]
    [InlineData("أفضل استخدام SQLite", MemoryKind.DeveloperPreference)]
    [InlineData("الدرس المستفاد: تحقق من المصدر", MemoryKind.BugLesson)]
    [InlineData("مطلوب: اختبار قاعدة البيانات", MemoryKind.TaskState)]
    public void Extraction_recognizes_limited_English_and_Arabic_candidate_markers(string text, MemoryKind kind)
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var candidate = Assert.Single(new MemoryIntelligence(store).Extract(grant, Import(store, grant, text)));
        Assert.Equal(kind, candidate.Kind); Assert.Equal(text, candidate.Content);
    }

    [Fact]
    public void Extraction_caps_work_and_requires_import_write_permissions()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var source = Import(store, grant, Enumerable.Range(0, 120).Select(i => "Decision: item " + i).ToArray());
        var intelligence = new MemoryIntelligence(store);
        Assert.Equal(100, intelligence.Extract(grant, source).Count);
        Assert.Throws<UnauthorizedAccessException>(() => intelligence.Extract(grant with { ReadImports = false }, source));
        Assert.Throws<UnauthorizedAccessException>(() => intelligence.Extract(grant with { WriteProject = false }, source));
        Assert.Empty(intelligence.Candidates(grant with { ReadImports = false }));
    }

    [Fact]
    public void Review_accepts_atomically_with_import_lineage_and_never_marks_current()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var source = Import(store, grant, "Decision: use local SQLite.");
        var intelligence = new MemoryIntelligence(store);
        var candidate = Assert.Single(intelligence.Extract(grant, source));
        var record = intelligence.Review(grant, candidate.Id, true)!;
        Assert.Equal(MemoryStatus.NeedsVerification, record.Status);
        Assert.Null(record.LastVerifiedAt);
        Assert.Equal("import", record.Source.Type); Assert.Equal(source, record.Source.Reference);
        Assert.Equal(candidate.Id, record.Source.Hash); Assert.Contains("m0", record.Source.Label);
        Assert.Equal(grant.ProjectId, record.ProjectId); Assert.Equal(MemoryScope.Project, record.Scope);
        Assert.Equal(record.Id, intelligence.Review(grant, candidate.Id, true)!.Id);
        Assert.Equal("accepted", Assert.Single(intelligence.Candidates(grant)).State);
        Assert.Single(store.Search(grant, "SQLite"));
        Assert.Empty(store.Search(grant with { ReadImports = false }, "SQLite"));
        Assert.Throws<InvalidOperationException>(() => store.Verify(grant, record.Id, box.Project));
    }

    [Fact]
    public void Rejection_never_writes_curated_memory_and_cannot_be_silently_reversed()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var intelligence = new MemoryIntelligence(store);
        var candidate = Assert.Single(intelligence.Extract(grant, Import(store, grant, "Decision: use Redis.")));
        Assert.Null(intelligence.Review(grant, candidate.Id, false));
        Assert.Null(intelligence.Review(grant, candidate.Id, false));
        Assert.Empty(store.Search(grant, "Redis"));
        Assert.Equal("rejected", Assert.Single(intelligence.Candidates(grant)).State);
        Assert.Equal("rejected", Assert.Single(intelligence.Extract(grant, candidate.Source)).State);
        Assert.Throws<InvalidOperationException>(() => intelligence.Review(grant, candidate.Id, true));
    }

    [Fact]
    public void Candidate_ids_and_source_deletion_cannot_cross_project_boundaries()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        var intelligence = new MemoryIntelligence(store);
        var source = Import(store, a, "Decision: use SQLite.");
        var candidate = Assert.Single(intelligence.Extract(a, source));
        Assert.Empty(intelligence.Candidates(b));
        Assert.Throws<UnauthorizedAccessException>(() => intelligence.Extract(b, source));
        Assert.Throws<UnauthorizedAccessException>(() => intelligence.Review(b, candidate.Id, true));
        Assert.Throws<UnauthorizedAccessException>(() => intelligence.Review(a with { ReadImports = false }, candidate.Id, true));
        intelligence.Review(a, candidate.Id, true);
        new MemoryIngestion(store).Delete(a, source);
        Assert.Empty(intelligence.Candidates(a)); Assert.Empty(store.Search(a, "SQLite"));
    }

    [Fact]
    public void Reviewed_task_candidates_have_expiry()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id); var intelligence = new MemoryIntelligence(store);
        var candidate = Assert.Single(intelligence.Extract(grant, Import(store, grant, "TODO: verify cache disposal")));
        Assert.True(intelligence.Review(grant, candidate.Id, true)!.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData("Use Redis for caching.", "Do not use Redis for caching.")]
    [InlineData("Use SSR for the dashboard.", "Use client-only rendering for the dashboard.")]
    [InlineData("نستخدم Redis للتخزين", "بلاش Redis للتخزين")]
    public async Task Explicit_opposing_constraints_are_only_advisory_without_a_model(string left, string right)
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var first = store.Record(grant, new() { Kind = MemoryKind.Decision, Content = left, Source = new("user", "a", "a") });
        var second = store.Record(grant, new() { Kind = MemoryKind.Decision, Content = right, Source = new("user", "b", "b") });
        var advisory = Assert.Single(await new MemoryIntelligence(store).RelatedAsync(grant, first.Id));
        Assert.Equal("possible-conflict", advisory.Kind); Assert.Equal(second.Id, advisory.B.Id);
        Assert.Contains("explicit", advisory.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(MemoryStatus.NeedsVerification, store.Get(grant, first.Id)!.Status);
        Assert.Equal(2, store.Search(grant, "").Count);
    }

    [Fact]
    public async Task Related_advisories_preserve_scope_kind_and_import_access()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        var first = store.Record(a, new() { Kind = MemoryKind.Decision, Content = "Use Redis.", Source = new("user", "a", "a") });
        store.Record(b, new() { Kind = MemoryKind.Decision, Content = "Avoid Redis.", Source = new("user", "b", "b") });
        store.Record(a, new() { Scope = MemoryScope.Global, Kind = MemoryKind.Decision, Content = "Avoid Redis.", Source = new("user", "g", "g") });
        store.Record(a, new() { Kind = MemoryKind.Architecture, Content = "Avoid Redis.", Source = new("user", "kind", "kind") });
        Assert.Empty(await new MemoryIntelligence(store).RelatedAsync(a, first.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new MemoryIntelligence(store).RelatedAsync(b, first.Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MemoryIntelligence(store).RelatedAsync(a, first.Id, new CancellationToken(true)));
    }
}
