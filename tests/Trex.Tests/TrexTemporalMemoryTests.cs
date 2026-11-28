using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class TrexTemporalMemoryTests
{
    [Fact]
    public void Past_state_resolves_exact_transitions_and_enforces_grants()
    {
        using var box = new Sandbox("memory-temporal");
        var store = new MemoryStore(Path.Combine(box.Project, "temporal.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var other = MemoryGrant.User(store.Project(Path.Combine(box.Project, "other")).Id);
        var first = store.Record(grant, Decision("runtime = 8", "decision-1"));
        var second = store.Supersede(grant, first.Id, Decision("runtime = 10", "decision-2"));
        var import = store.Record(grant, Decision("runtime snapshot", "snapshot:fixture") with { Source = new("snapshot", "snapshot:fixture", "Fixture") });
        var shared = store.Record(grant, Decision("runtime guidance", "shared") with { Scope = MemoryScope.Global });
        store.Record(other, Decision("runtime private other project", "other"));
        var restricted = grant with { ReadImports = false, ReadGlobal = false };

        Assert.Empty(store.SearchAsOf(restricted, "runtime", first.CreatedAt.AddTicks(-1)));
        Assert.Equal(first.Id, Assert.Single(store.SearchAsOf(restricted, "runtime", first.CreatedAt)).Record.Id);
        Assert.Equal(first.Id, Assert.Single(store.SearchAsOf(restricted, "runtime", second.CreatedAt.AddTicks(-1))).Record.Id);
        var exact = Assert.Single(store.SearchAsOf(restricted, "runtime", second.CreatedAt.ToOffset(TimeSpan.FromHours(3)))).Record;
        Assert.Equal(second.Id, exact.Id);
        Assert.Equal(first.Id, exact.Supersedes);
        Assert.Equal("decision-2", exact.Source.Reference);
        Assert.Equal(new[] { second.Id, import.Id, shared.Id }.Order(), store.SearchAsOf(grant, "runtime", DateTimeOffset.UtcNow).Select(hit => hit.Record.Id).Order());
    }

    [Fact]
    public async Task Archive_restore_expiry_and_changed_file_are_accounted_for()
    {
        using var box = new Sandbox("memory-temporal-file");
        var store = new MemoryStore(Path.Combine(box.Project, "temporal.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        File.WriteAllText(Path.Combine(box.Project, "decision.txt"), "original");
        var item = store.Record(grant, Decision("journal ORIGINAL_SECRET_LIKE_FIXTURE_TEXT", "unused") with
        {
            Source = new("file", "decision.txt", "Fixture", MemoryHashes.FileHash(box.Project, "decision.txt")),
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        store.Archive(grant, item.Id);
        var archived = store.Get(grant, item.Id)!.UpdatedAt;
        store.RestoreArchived(grant, item.Id);
        var restored = store.Get(grant, item.Id)!.UpdatedAt;
        Assert.Single(store.SearchAsOf(grant, "journal", item.CreatedAt));
        Assert.Empty(store.SearchAsOf(grant, "journal", archived));
        Assert.Single(store.SearchAsOf(grant, "journal", restored));
        Assert.Empty(store.SearchAsOf(grant, "journal", item.ExpiresAt!.Value));

        File.WriteAllText(Path.Combine(box.Project, "decision.txt"), "changed");
        var tools = new MemoryTools(store, grant, box.Project);
        await Assert.ThrowsAsync<ArgumentException>(() => tools.CallAsync("memory.search_as_of", JsonSerializer.SerializeToElement(new { query = "journal" }), default));
        var result = await tools.CallAsync("memory.search_as_of", JsonSerializer.SerializeToElement(new { query = "journal", as_of = item.CreatedAt.ToString("O") }), default);
        var response = JsonSerializer.Serialize(result);
        Assert.Contains("source-changed", response);
        Assert.DoesNotContain(item.Content, response);
    }

    [Fact]
    public void Conflicting_values_retain_both_sources_until_explicit_supersession()
    {
        using var box = new Sandbox("memory-conflicting-values");
        var store = new MemoryStore(Path.Combine(box.Project, "temporal.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var old = store.Record(grant, Decision("renderer = CPU", "source-1"));
        var current = store.Record(grant, Decision("renderer = GPU", "source-2"));
        store.Record(grant, Decision("renderer = Unrelated", "source-shared") with { Scope = MemoryScope.Global });
        var conflict = Assert.Single(store.Conflicts(grant, "renderer"));
        Assert.Equal(new[] { "source-1", "source-2" }, new[] { conflict.A.Source.Reference, conflict.B.Source.Reference }.Order());
        store.Supersede(grant, old.Id, Decision("renderer = GPU", "source-3"));
        Assert.Empty(store.Conflicts(grant, "renderer"));
        Assert.NotNull(store.Get(grant, current.Id));
    }

    private static MemoryRecord Decision(string text, string reference) => new()
    {
        Content = text, Source = new("user", reference, "Fixture"), Kind = MemoryKind.Decision, Confidence = 0.75
    };
}
