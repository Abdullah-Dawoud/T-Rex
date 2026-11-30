using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryTests
{
    private static MemoryRecord Record(string text, MemoryKind kind = MemoryKind.Architecture) => new()
    {
        Content = text, Kind = kind, Source = new MemorySource("user", "statement", "Explicit user statement"),
    };

    [Fact]
    public void Project_and_global_access_are_enforced_before_retrieval()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = store.Project(box.Project);
        var b = store.Project(Path.Combine(box.Root, "other"));
        var ga = MemoryGrant.User(a.Id);
        store.Record(ga, Record("Alpha payment architecture"));
        store.Record(MemoryGrant.User(b.Id), Record("Beta payment architecture"));
        store.Record(ga, Record("Global payment convention") with { Scope = MemoryScope.Global });
        var limited = new MemoryGrant(a.Id, ReadProject: true);
        Assert.Single(store.Search(limited, "payment"));
        Assert.Equal(2, store.Search(ga, "payment").Count);
        Assert.Throws<UnauthorizedAccessException>(() => store.Record(limited, Record("denied")));
        Assert.DoesNotContain(store.Search(ga, "payment"), hit => hit.Record.Content.Contains("Beta"));
    }

    [Fact]
    public void Supersession_is_atomic_and_preserves_history_and_provenance()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var old = store.Record(grant, Record("Use Redis", MemoryKind.Decision));
        var next = store.Supersede(grant, old.Id, Record("Avoid Redis", MemoryKind.Decision));
        Assert.Equal(next.Id, store.Get(grant, old.Id)!.SupersededBy);
        Assert.Single(store.Search(grant, "Redis"));
        Assert.Equal(2, store.Search(grant, "Redis", includeHistory: true).Count);
        Assert.Equal("statement", store.Get(grant, next.Id)!.Source.Reference);
        Assert.Throws<InvalidOperationException>(() => store.Supersede(grant, old.Id, Record("third")));
    }

    [Fact]
    public async Task Expiry_and_hash_changes_require_current_verification()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "code.cs"), "version one");
        var item = store.Record(grant, Record("Payment source summary") with
        {
            Source = new MemorySource("file", "code.cs", "Source file", MemoryHashes.FileHash(box.Project, "code.cs")),
        });
        store.Verify(grant, item.Id, box.Project);
        File.WriteAllText(Path.Combine(box.Project, "code.cs"), "version two");
        var context = (await new MemoryContextEngine(store).BuildAsync(grant, "payment", box.Project));
        Assert.Contains(context.Items, hit => hit.Record.Status == MemoryStatus.NeedsVerification);
        Assert.Contains("verify", context.Text, StringComparison.OrdinalIgnoreCase);
        store.Record(grant, Record("Expired payment detail") with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) });
        Assert.DoesNotContain(store.Search(grant, "payment"), hit => hit.Record.Content.Contains("Expired"));
    }

    [Fact]
    public void Records_reject_secrets_invalid_input_and_cross_project_links()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = MemoryGrant.User(store.Project(box.Project).Id);
        var b = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        var foreign = store.Record(b, Record("Private architecture"));
        Assert.Null(store.Get(a, foreign.Id));
        Assert.Throws<ArgumentException>(() => store.Record(a, Record("password=highlysecretvalue")));
        Assert.Throws<ArgumentException>(() => store.Record(a, Record("")));
        Assert.Throws<UnauthorizedAccessException>(() => store.Link(a, foreign.Id, foreign.Id, "related"));
    }

    [Fact]
    public void Existing_json_data_is_untouched_and_project_relocation_is_explicit()
    {
        using var box = new Sandbox();
        var settings = Path.Combine(box.Home, "settings.json");
        File.WriteAllText(settings, "{\"schema_version\":7}");
        var database = Path.Combine(box.Home, "memory.db");
        var store = new MemoryStore(database);
        var original = store.Project(box.Project);
        var moved = Path.Combine(box.Root, "moved");
        store.RelocateProject(original.Id, moved);
        Assert.Equal(original.Id, new MemoryStore(database).Project(moved).Id);
        Assert.Equal("{\"schema_version\":7}", File.ReadAllText(settings));
    }

    [Fact]
    public async Task Concurrent_writers_do_not_lose_records()
    {
        using var box = new Sandbox();
        var database = Path.Combine(box.Home, "memory.db");
        var store = new MemoryStore(database);
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() =>
            new MemoryStore(database).Record(grant, Record("Concurrent payment " + i)))));
        Assert.Equal(24, store.Search(grant, "concurrent", limit: 50).Count);
    }
}
