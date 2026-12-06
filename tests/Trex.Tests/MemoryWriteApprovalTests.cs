using System.Text.Json;
using Trex.Core.Memory;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 27: the memory write approval showed only the operation name and always said the change stays in this project.
/// It now shows the text that would be stored, the record a supersede replaces, the source, and the real destination.
/// </summary>
public sealed class MemoryWriteApprovalTests
{
    [Fact]
    public void A_supersede_shows_the_text_and_the_record_it_replaces()
    {
        var request = RequestEngine.MemoryWriteApproval(new MemoryWriteProposal("memory.supersede", "Builds use the release profile.", "Workflow",
            "rec-123", "file", "docs/BUILD.md", false, ""), "Fixture agent");
        Assert.Contains("Text to store: Builds use the release profile.", request.Detail);
        Assert.Contains("Replaces record: rec-123", request.Detail);
        Assert.Contains("Source: file · docs/BUILD.md", request.Detail);
        Assert.Contains("The change stays in this project's memory.", request.Detail);
        Assert.Equal("Builds use the release profile.", request.Payload);
    }

    [Fact]
    public void A_global_write_says_it_goes_to_global_memory()
    {
        var request = RequestEngine.MemoryWriteApproval(new MemoryWriteProposal("memory.record", "Prefer short commits.", "", "", "", "", true, ""), "Fixture agent");
        Assert.Contains("global memory", request.Detail);
        Assert.DoesNotContain("this project's memory", request.Detail);
    }

    [Fact]
    public async Task The_tool_passes_what_the_write_would_store_to_the_approval()
    {
        using var box = new Sandbox("memory-write-approval");
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        MemoryWriteProposal? seen = null;
        var tools = new MemoryTools(store, grant, box.Project) { ApproveWrite = (proposal, _) => { seen = proposal; return Task.FromResult(false); } };
        var arguments = JsonDocument.Parse("""{"id":"rec-9","content":"New text","kind":"Workflow","source_type":"file","source_reference":"README.md"}""").RootElement;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => tools.CallAsync("memory.supersede", arguments, default));
        Assert.NotNull(seen);
        Assert.Equal("memory.supersede", seen!.Operation);
        Assert.Equal("New text", seen.Content);
        Assert.Equal("rec-9", seen.RecordId);
        Assert.Equal("README.md", seen.SourceReference);
        Assert.False(seen.Global);
    }
}
