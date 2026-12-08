using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 76: in Auto team mode the keyword match is only a suggestion. The planner reads the request, confirms or changes the
/// teams, and the plan states which teams it chose.
/// </summary>
public sealed class AutoTeamPlannerChoiceTests
{
    // "logo" is a strong graphics cue, but the request asks for a code fix.
    private const string Request = "Fix the broken logo link in the website footer code";

    [Fact]
    public void The_keyword_match_still_suggests_graphics()
    {
        Assert.Equal(["graphic-design-photo"], AutoTeams.Select(Request).TeamIds);
    }

    [Fact]
    public async Task The_planner_choice_replaces_the_keyword_suggestion_and_is_stated()
    {
        using var sandbox = new Sandbox("auto-team-choice");
        sandbox.LeaderPlans(
            """{"teams":["software-builder"],"goal_status":"COMPLETE","reason":"The proposal text is the answer.","verification":"Read the request.","tasks":[]}""");
        var core = sandbox.Core();
        Assert.True(AutoTeams.IsActive(core.Settings, null));
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, Request, new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var stated = Assert.Single(session.Timeline, entry => entry.Text.StartsWith("Teams chosen by the planner", StringComparison.Ordinal));
        Assert.Contains("Software Engineering", stated.Text, StringComparison.Ordinal);
        Assert.Contains("suggestion from the request's words was", stated.Text, StringComparison.Ordinal);
        Assert.Equal("Software Engineering", session.Team);
    }

    [Fact]
    public async Task A_plan_without_a_choice_keeps_the_suggestion_and_says_so()
    {
        using var sandbox = new Sandbox("auto-team-kept");
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Read the request.","tasks":[]}""");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, Request, new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        Assert.Contains(session.Timeline, entry => entry.Text.StartsWith("Teams:", StringComparison.Ordinal) && entry.Text.Contains("the planner did not choose", StringComparison.Ordinal));
    }
}
