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
        // Two separate facts a person needs, asserted separately so either can go missing on its own: the treatment line names the
        // fresh review as what completion needs, and the review line names the reviewer and says whether it was independent.
        var treatment = Assert.Single(result.Timeline, entry => entry.Text.StartsWith("Department treatment: Sensitive", StringComparison.Ordinal));
        Assert.Contains("completion needs a fresh review", treatment.Text, StringComparison.Ordinal);
        var review = Assert.Single(result.Timeline, entry => entry.Text.StartsWith("Fresh sensitive review:", StringComparison.Ordinal));
        Assert.True(review.Text.Contains("A second pair of eyes:", StringComparison.Ordinal)
            || review.Text.Contains("not independent", StringComparison.Ordinal), review.Text);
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
