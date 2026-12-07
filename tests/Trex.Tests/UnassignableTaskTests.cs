namespace Trex.Tests;

/// <summary>
/// Work order item 87: when every agent is ruled out for a task, the task is reported as not assigned with the reason, instead of being
/// handed to the leader the filters just rejected and failing later.
/// </summary>
public sealed class UnassignableTaskTests
{
    [Fact]
    public async Task A_write_task_with_only_read_only_agents_is_reported_not_dispatched()
    {
        using var sandbox = new Sandbox("unassignable-task");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Write it.","tasks":[{"id":"a","title":"Write notes","objective":"Create notes.txt","executor":"Auto","dependencies":[],"affected_files":["notes.txt"]}]}""",
            """{"goal_status":"BLOCKED","reason":"No agent can change files.","verification":"","tasks":[]}""");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]).Select(member => member with { CanWrite = false }).ToList();
        var engine = core.CreateRequest(sandbox.Project, "Create notes.txt", new ScriptedHost(), members, profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var task = Assert.Single(session.Tasks);
        Assert.Equal(Trex.Core.Sessions.TaskState.Skipped, task.State);
        Assert.StartsWith("Not assigned:", task.Error, StringComparison.Ordinal);
        Assert.Contains("cannot change files (read-only)", task.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(sandbox.FakeLog(), line => line.Contains("|executor|", StringComparison.Ordinal));
        Assert.Contains(session.Timeline, item => item.Text.Contains("not assigned:", StringComparison.Ordinal));
    }
}
