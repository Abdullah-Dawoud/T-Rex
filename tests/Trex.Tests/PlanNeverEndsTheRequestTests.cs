using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>A planner whose reply has the wrong shape never ends the request, and a real stop is said in one sentence.</summary>
public sealed class PlanNeverEndsTheRequestTests
{
    [Fact]
    public async Task A_reply_no_plan_can_be_read_from_is_done_by_the_agent_itself()
    {
        using var box = new Sandbox("plan-shape");
        box.LeaderPlans("""{"weather":"sunny"}""", """{"weather":"still sunny"}""");
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Build a landing page for a software company", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []).RunAsync(default);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.StartsWith("Checked the project", session.Outcome!.Reason, StringComparison.Ordinal); // the agent's own words, not JSON
        Assert.DoesNotContain(session.Timeline, entry => entry.Kind == TimelineKind.Failed || entry.Text.Contains("invalid", StringComparison.OrdinalIgnoreCase)
            || entry.Text.Contains("not valid", StringComparison.OrdinalIgnoreCase) || entry.Text.Contains("provisional", StringComparison.Ordinal));
    }

    /// <summary>The reply that once ended a request: good questions, no goal_status, eight choices where six were allowed.</summary>
    [Fact]
    public async Task Questions_with_many_choices_reach_the_person_and_the_work_goes_on()
    {
        using var box = new Sandbox("plan-questions");
        var choices = string.Join(",", Enumerable.Range(1, 8).Select(index => $$"""{"id":"c{{index}}","label":"Service {{index}}"}"""));
        box.LeaderPlans($$"""{"trex_question":true,"questions":[{"id":"services","prompt":"Which services should the ad show?","multi_select":true,"options":[{{choices}}]}]}""",
            """{"goal_status":"COMPLETE","reason":"The plan is ready.","verification":"Read the answers.","tasks":[]}""");
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var host = new ScriptedHost(ApprovalDecision.Allow, "Service 1 and Service 8");
        var session = await core.CreateRequest(box.Project, "Build an ad for a software company", host,
            core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []).RunAsync(default);
        Assert.True(session.Status == SessionStatus.Complete, session.Outcome!.Reason + "\n" + string.Join("\n", session.Timeline.Select(entry => entry.Text)));
        Assert.Equal(8, Assert.Single(Assert.Single(session.QuestionHistory).Questions).Options.Count);
        Assert.DoesNotContain(session.Runs, run => run.Purpose.Contains("repair", StringComparison.Ordinal)); // understood the first time
    }

    [Theory]
    [InlineData("OpenCode stopped with exit code 1. Free usage limit reached. Free models work in OpenCode (https://opencode.ai)", "OpenCode has used up its limit. Choose another agent, or continue when the limit resets.")]
    [InlineData("Claude Code stopped with exit code 1. You've hit your weekly limit · resets 7pm (Europe/Istanbul)", "(resets 7pm (Europe/Istanbul))")]
    [InlineData("Claude Code stopped with exit code 1. Failed to authenticate: OAuth session expired and could not be refreshed", "is signed out. Sign in")]
    [InlineData("Antigravity stopped with exit code 1. invalid model selection (--model \"m\" --effort \"low\")", "Choose another model")]
    [InlineData("API error (attempt 3): UNAVAILABLE (code 503): No capacity available", "busy right now")]
    [InlineData("Codex used up the consumption you allowed.", "Raise Consumption")]
    [InlineData("Something nobody has seen", "")]
    public void A_real_stop_is_one_plain_sentence(string reason, string expected)
    {
        var said = PlainProblem.Of(reason, reason.Split(' ')[0]);
        if (expected.Length == 0) Assert.Equal("", said); else Assert.Contains(expected, said);
        Assert.DoesNotContain("http", said);
        Assert.DoesNotContain("exit code", said);
    }
}
