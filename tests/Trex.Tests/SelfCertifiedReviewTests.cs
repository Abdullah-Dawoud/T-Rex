namespace Trex.Tests;

/// <summary>
/// Work order item 93: with no independent reviewer configured, the fresh sensitive review fell back to the leader or an agent that did
/// the work and was presented as an independent review. The plan and the review now say it is self-certified.
/// </summary>
public sealed class SelfCertifiedReviewTests
{
    [Fact]
    public async Task A_sensitive_request_with_no_reviewer_configured_states_the_review_is_self_certified()
    {
        using var sandbox = new Sandbox("self-certified-review");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        var stated = result.Timeline.FindIndex(entry => entry.Text.StartsWith("No independent reviewer is configured", StringComparison.Ordinal));
        var review = result.Timeline.FindIndex(entry => entry.Text.StartsWith("Fresh sensitive review:", StringComparison.Ordinal));
        Assert.True(stated >= 0, timeline);
        Assert.True(review > stated, timeline);
        Assert.Contains("self-certified", result.Timeline[review].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("same provider may cover", timeline, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agent_that_planned_the_work_is_not_independent_after_another_agent_takes_over_as_leader()
    {
        // The reviewer pinned for the review round takes over as leader, so the planner is no longer the leader. It planned the work, so it
        // is still not a fresh pair of eyes on it.
        using var sandbox = new Sandbox("planner-not-independent");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""",
            """{"result":"DEPARTMENT_REVIEW_PASS\nOutline checked against the project sources."}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        core.Settings.DepartmentOverrides["software-builder"] = new() { AgentPins = new() { ["reviewer"] = "opencode" } };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity", "opencode"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        var review = result.Timeline.FindIndex(entry => entry.Text.StartsWith("Fresh sensitive review:", StringComparison.Ordinal));
        Assert.True(review >= 0, timeline);
        Assert.Contains("self-certified", result.Timeline[review].Text, StringComparison.Ordinal);
        Assert.Contains("No independent reviewer is configured", timeline, StringComparison.Ordinal);
        // The badge is asserted where the gate passes; this fixture stops at a failed gate, so there is no badge to read here.
    }

    [Fact]
    public async Task An_agent_that_did_not_plan_or_run_a_task_is_an_independent_reviewer()
    {
        using var sandbox = new Sandbox("independent-reviewer-available");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity", "opencode", "claude-code"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        var review = result.Timeline.FindIndex(entry => entry.Text.StartsWith("Fresh sensitive review:", StringComparison.Ordinal));
        Assert.True(review >= 0, timeline);
        Assert.Contains("A second pair of eyes", result.Timeline[review].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("No independent reviewer is configured", timeline, StringComparison.Ordinal);
    }
}
