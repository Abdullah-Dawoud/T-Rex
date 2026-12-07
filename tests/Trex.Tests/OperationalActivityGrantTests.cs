using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

// Work order item 103: the memory grant was raised in code (WriteProject = true) to record the activity row.
public sealed class OperationalActivityGrantTests
{
    [Fact]
    public void With_project_memory_writes_off_the_activity_row_is_kept_and_no_memory_is_written()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "grant.db"));
        var readOnly = MemoryGrant.User(store.Project(box.Project).Id) with { WriteProject = false, ReadGlobal = false, ReadImports = false };
        var session = new Session { Project = box.Project, Request = "Read-only memory run", Status = SessionStatus.Complete,
            Messages = [new() { Type = MessageType.Result, Text = "Decision: keep read-only memory untouched." }] };

        NativeSessionRecorder.Capture(store, readOnly, session);

        Assert.Contains(store.Activities(readOnly, ""), entry => entry.Id == "session-" + session.Id);
        Assert.Empty(store.Search(readOnly, "read-only memory untouched"));
    }

    [Fact]
    public void The_operational_record_needs_project_read_and_curated_activity_still_needs_write()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "grant.db"));
        var project = store.Project(box.Project).Id;
        var entry = new AgentLedgerEntry { Id = "a1", Agent = "Trex", Task = "check grant", StartedAt = DateTimeOffset.UtcNow, EndedAt = DateTimeOffset.UtcNow };
        var readOnly = MemoryGrant.User(project) with { WriteProject = false };

        Assert.Throws<UnauthorizedAccessException>(() => store.RecordActivity(readOnly, entry));
        Assert.Throws<UnauthorizedAccessException>(() => store.RecordOperationalActivity(new MemoryGrant(project), entry));
        store.RecordOperationalActivity(readOnly, entry);
        Assert.Single(store.Activities(readOnly, ""));
    }

    [Fact]
    public void No_code_raises_a_memory_grant_to_allow_writes()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src"));
        var raised = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("with { WriteProject = true }", StringComparison.Ordinal)).ToArray();
        Assert.Empty(raised);
    }
}
