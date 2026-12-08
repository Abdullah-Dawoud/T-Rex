namespace Trex.Tests;

/// <summary>
/// Review item 5, end to end: in a sensitive department the only reviewer available is the agent that leads the work. The review passes, the
/// request finishes, and the state the engine hands on says the work was self-checked, so it is never presented as an independent review.
/// </summary>
public sealed class ReviewGateSelfCheckedTests
{
    [Fact]
    public async Task A_sensitive_request_whose_only_reviewer_is_the_leader_finishes_as_self_checked()
    {
        using var sandbox = new Sandbox("self-checked-end-to-end");
        // The reviewer answers the way a passing review does; the leader is still the only reviewer available here.
        sandbox.Mode("codex", "department-review-pass");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Plan it.","tasks":[{"id":"a","title":"Migration outline","objective":"Outline the database migration for the orders table","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Complete","verification":"Outline written","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create an outline for the next release", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var result = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", result.Timeline.Select(entry => entry.Text));
        Assert.True(Trex.Core.Sessions.SessionStatusText.IsSuccessful(result.Status), $"{result.Status} | {result.Outcome?.ReviewStatus}\n{timeline}");
        // The work continued, and the state says it was checked by its author, not by an independent party.
        Assert.Equal(Trex.Core.Orchestration.ReviewStatus.SelfChecked, result.Outcome!.ReviewStatus);
        Assert.Contains(result.Timeline, entry => entry.Text.StartsWith("Review result: checked, but not independently", StringComparison.Ordinal));
        Assert.DoesNotContain("the required fresh review passed", result.Outcome.Reason, StringComparison.Ordinal);
    }
}
