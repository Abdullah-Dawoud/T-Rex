namespace Trex.Tests;

/// <summary>
/// Work order item 75: the department's sensitive treatment is decided once per request and carried, so the treatment the plan states
/// and the completion gate agree, including for sensitive planned work that names no files.
/// </summary>
public sealed class DepartmentTreatmentTests
{
    [Fact]
    public async Task Sensitive_planned_work_without_files_is_stated_in_the_plan_and_gated_at_completion()
    {
        using var sandbox = new Sandbox("department-treatment");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        var stated = result.Timeline.FindIndex(entry => entry.Text.StartsWith("Department treatment: Sensitive", StringComparison.Ordinal));
        var gated = result.Timeline.FindIndex(entry => entry.Text.StartsWith("Fresh sensitive review", StringComparison.Ordinal));
        Assert.True(stated >= 0, string.Join("\n", result.Timeline.Select(entry => entry.Text)));
        Assert.True(gated > stated, string.Join("\n", result.Timeline.Select(entry => entry.Text)));
        // Two reviews run for sensitive work and the timeline says what each one is for, so the second is not read as a pointless repeat.
        Assert.Contains(result.Timeline, entry => entry.Text.Contains("this round decides whether the work is finished", StringComparison.Ordinal));
        Assert.Contains(result.Timeline, entry => entry.Text.StartsWith("Fresh sensitive review:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Routine_planned_work_is_not_gated_as_sensitive()
    {
        using var sandbox = new Sandbox("department-treatment-routine");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Outline","objective":"Outline the next release","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        Assert.DoesNotContain(result.Timeline, entry => entry.Text.StartsWith("Department treatment: Sensitive", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Timeline, entry => entry.Text.StartsWith("Fresh sensitive review", StringComparison.Ordinal));
    }
}
