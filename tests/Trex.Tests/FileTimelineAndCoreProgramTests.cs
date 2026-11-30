using Trex.Core.Memory;
using Trex.Core.Orchestration;

namespace Trex.Tests;

public sealed class FileTimelineAndCoreProgramTests
{
    [Fact]
    public void File_edited_in_three_sessions_becomes_one_chronological_timeline_in_the_prompt()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var start = DateTimeOffset.UtcNow.AddHours(-3);
        // Recorded out of order on purpose.
        store.RecordActivity(grant, new() { Agent = "Gemini", Task = "add retries", FilesChanged = ["src\\Pay.cs"], SessionId = "s-bbbbbbbb", StartedAt = start.AddHours(1) });
        store.RecordActivity(grant, new() { Agent = "Claude", Task = "create service", FilesChanged = ["src/Pay.cs"], SessionId = "s-aaaaaaaa", StartedAt = start });
        store.RecordActivity(grant, new() { Agent = "Codex", Task = "fix rounding", FilesChanged = ["src/pay.cs"], SessionId = "s-cccccccc", StartedAt = start.AddHours(2) });

        var timeline = store.FileHistory(grant, "src/Pay.cs");
        Assert.Equal(3, timeline.Sessions);
        Assert.Equal(["Claude", "Gemini", "Codex"], timeline.Entries.Select(entry => entry.Agent));

        var text = new MemoryContextEngine(store).Build(grant, "please change src/Pay.cs", box.Project).Text;
        Assert.Contains("FILE HISTORY", text);
        Assert.True(text.IndexOf("create service", StringComparison.Ordinal) < text.IndexOf("add retries", StringComparison.Ordinal));
        Assert.True(text.IndexOf("add retries", StringComparison.Ordinal) < text.IndexOf("fix rounding", StringComparison.Ordinal));
    }

    [Fact]
    public void File_changed_in_one_session_adds_no_history_block()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.RecordActivity(grant, new() { Agent = "Claude", Task = "create", FilesChanged = ["a.cs"], SessionId = "s1" });
        Assert.Equal("", store.FileTimelineContext(grant, "edit a.cs"));
    }

    [Theory]
    [InlineData("graphify", true)]
    [InlineData("graphify-local", true)]
    [InlineData("cisco-skill-scanner", true)]
    [InlineData("Skill-Scanner", true)]
    [InlineData("run_script", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_two_core_programs_are_elevated(string? id, bool core) => Assert.Equal(core, ExecutionAccess.IsCoreProgram(id));
}
