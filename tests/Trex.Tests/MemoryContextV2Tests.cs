using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryContextV2Tests
{
    [Fact]
    public async Task Context_explains_categories_and_never_marks_preview_sent()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "SQLite chosen for local transactions", Kind = MemoryKind.Decision, Source = new("user", "decision", "Decision") });
        var result = (await new MemoryContextEngine(store).BuildAsync(grant, "Why SQLite?", box.Project, 700));
        Assert.True(result.Text.Length <= 700);
        Assert.Equal("decision", result.Intent);
        Assert.False(result.Submitted);
        Assert.Equal(MemorySearchMode.Lexical, result.EffectiveMode);
        Assert.All(result.Evidence, e => Assert.True(e.Characters > 0));
    }
}
