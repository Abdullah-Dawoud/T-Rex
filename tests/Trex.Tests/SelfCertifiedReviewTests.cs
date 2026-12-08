using Trex.Core.Sessions;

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
        Assert.Contains("not independent", result.Timeline[review].Text, StringComparison.Ordinal);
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
        Assert.Contains("not independent", result.Timeline[review].Text, StringComparison.Ordinal);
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

    /// <summary>A sensitive department with a pinned reviewer, a spare agent that did nothing, and a scripted gate verdict.</summary>
    private static async Task<Session> SensitiveRun(string name, string gateVerdict)
    {
        using var sandbox = new Sandbox(name);
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        core.Settings.DepartmentOverrides["software-builder"] = new() { AgentPins = new() { ["reviewer"] = "opencode" } };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity", "opencode", "claude-code"]), profile, [], []);
        Environment.SetEnvironmentVariable("FAKE_REVIEW_MODE", gateVerdict);
        try { return await engine.RunAsync(CancellationToken.None); }
        finally { Environment.SetEnvironmentVariable("FAKE_REVIEW_MODE", null); }
    }

    [Fact]
    public async Task A_passing_gate_by_an_independent_reviewer_is_recorded_as_a_review_not_as_self_certified()
    {
        // The pinned reviewer ran the review round and took over the lead, so it is not the fresh reviewer. The spare agent planned and ran
        // nothing, so it is: the gate passed by an independent agent and the badge must say a review was recorded, not that it was self-certified.
        var result = await SensitiveRun("gate-pass-independent", "pass");

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        Assert.Equal("Agent review recorded", result.Outcome!.ReviewStatus);
        Assert.Contains("A second pair of eyes", timeline, StringComparison.Ordinal);
        Assert.DoesNotContain("self-certified", timeline, StringComparison.Ordinal);
        Assert.Equal(SessionStatus.Complete, result.Status);
        // The user-facing headline says the work finished, not that anything still needs a review.
        Assert.Equal("Request completed.", result.Outcome!.Headline);
        Assert.DoesNotContain("review", result.Outcome!.Headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_failed_gate_is_recorded_as_a_failed_review()
    {
        var result = await SensitiveRun("gate-fail-recorded", "fail");

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        Assert.Equal("Review Failed", result.Outcome!.ReviewStatus);
        Assert.Contains("Review result: did not pass", timeline, StringComparison.Ordinal);
        Assert.NotEqual(SessionStatus.Complete, result.Status);
    }

    [Fact]
    public async Task A_failed_review_is_never_recorded_as_a_done_line()
    {
        // The review that guards the work failed, so the request is not a clean success: a green Done line is what both a person and a
        // script read as "fine", and it contradicts the rule that a failed review is never complete.
        var result = await SensitiveRun("gate-fail-not-done", "fail");

        Assert.NotEqual(SessionStatus.Complete, result.Status);
        var label = SessionStatusText.Label(result.Status, productionReady: true);
        var completion = Assert.Single(result.Timeline, entry => entry.Text == label);
        Assert.NotEqual(TimelineKind.Done, completion.Kind);
    }
    [Fact]
    public async Task A_passing_gate_with_no_independent_agent_keeps_the_self_certified_badge()
    {
        // Two agents only: the leader plans and the executor does the task, so the gate can only be given by an agent that leads or did the
        // work. The review round that follows must not overwrite that with "Agent review recorded".
        using var sandbox = new Sandbox("gate-pass-self-certified");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);
        Environment.SetEnvironmentVariable("FAKE_REVIEW_MODE", "pass");
        Session result;
        try { result = await engine.RunAsync(CancellationToken.None); }
        finally { Environment.SetEnvironmentVariable("FAKE_REVIEW_MODE", null); }

        // The merged engine records this state as ReviewStatus.SelfChecked; the older path in this tree writes "Self-certified review".
        // Both are the same outcome and both must reach the badge, and neither may read as a review that was recorded.
        Assert.True(result.Outcome!.ReviewStatus is "SelfChecked" or "Self-certified review", result.Outcome!.ReviewStatus);
    }
}
