using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryStreamingTests
{
    private sealed class Progress(Action<ImportProgress> action) : IProgress<ImportProgress>
    { public void Report(ImportProgress value) => action(value); }

    [Fact]
    public async Task Streaming_chatgpt_cancellation_preserves_units_and_retry_is_idempotent()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id); var ingestion = new MemoryIngestion(store);
        var file = Path.Combine(box.Root, "export.json");
        var chat = "{\"id\":\"ID\",\"title\":\"Decision\",\"current_node\":\"a\",\"mapping\":{\"a\":{\"parent\":null,\"message\":{\"id\":\"m\",\"author\":{\"role\":\"user\"},\"content\":{\"parts\":[\"Decision: preserve project isolation.\"]}}}}}";
        await File.WriteAllTextAsync(file, "[" + chat.Replace("ID", "one") + "," + chat.Replace("ID", "two") + "]");
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ingestion.ImportFileAsync(grant, "chatgpt", file, box.Project, new Progress(_ => cancel.Cancel()), cancel.Token));
        Assert.Single(ingestion.Search(grant, ""));
        Assert.Equal(2, await ingestion.ImportFileAsync(grant, "chatgpt", file, box.Project));
        Assert.Equal(2, ingestion.Search(grant, "").Count);
        Assert.Equal(2, await ingestion.ImportFileAsync(grant, "chatgpt", file, box.Project));
        Assert.Equal(2, ingestion.Search(grant, "").Count);
    }

    [Fact]
    public async Task Classification_uses_only_explicitly_authorized_projects_and_ambiguous_paths_abstain()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var a = store.Project(box.Project); var b = store.Project(Path.Combine(box.Root, "another"));
        var conversation = new ImportedConversation("test", "c", "Project discussion", DateTimeOffset.UnixEpoch,
            [new("m", "user", a.Path + " and " + b.Path, null)]);
        var ingestion = new MemoryIngestion(store);
        var onlyA = await ingestion.ClassifyAsync(conversation, [MemoryGrant.User(a.Id)]);
        Assert.Single(onlyA); Assert.Equal(a.Id, onlyA[0].ProjectId);
        var both = await ingestion.ClassifyAsync(conversation, [MemoryGrant.User(a.Id), MemoryGrant.User(b.Id)]);
        Assert.Equal(2, both.Count); Assert.All(both, suggestion => Assert.False(suggestion.AutoAssignable));
    }

    [Fact]
    public async Task Mcp_modes_report_fallback_and_code_requires_explicit_grant()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, ReadProject: true);
        var tools = new MemoryTools(store, grant, box.Project);
        var response = await tools.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { query = "payment", mode = "semantic" }), default);
        var json = JsonSerializer.Serialize(response);
        Assert.Contains("EffectiveMode", json); Assert.Contains("lexical", json, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.CallAsync("memory.code", JsonSerializer.SerializeToElement(new { query = "Payment" }), default));
        tools.ReportClient("client", "1"); Assert.Equal("client 1", tools.ClientIdentity);
    }
}
