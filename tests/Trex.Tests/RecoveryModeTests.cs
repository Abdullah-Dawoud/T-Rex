using Trex.Core.Runtime;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 97: the three recovery modes were only compared with StaySelected, so "Ask before switching" never asked and was
/// the same as "Preapproved". Each mode now does what it says on a forced handoff.
/// </summary>
public sealed class RecoveryModeTests
{
    private static async Task<(TrexRecoveryPolicyTests.RecoveryAdapter Next, ScriptedHost Host, Session Session)> HandoffAsync(string name, RecoveryMode mode, ApprovalDecision answer)
    {
        using var box = new Sandbox(name);
        var failed = new TrexRecoveryPolicyTests.RecoveryAdapter("first", box.Platform, _ => new() { Outcome = RunOutcome.Failed, Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") });
        var next = new TrexRecoveryPolicyTests.RecoveryAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Answer from the next agent" });
        var a = new TeamMember(failed, null, null, false, PrivacyKind.Local);
        var b = new TeamMember(next, null, null, false, PrivacyKind.Local);
        var host = new ScriptedHost(answer);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Inspect source", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [a, b], Leader = a, MaxAutoFallbacks = 2, Recovery = new() { Mode = mode } }, new AgentRegistry(box.Platform, [failed, next]), host);
        var session = await engine.RunAsync(default);
        return (next, host, session);
    }

    [Fact]
    public async Task Ask_before_switching_asks_and_switches_on_yes()
    {
        var (next, host, _) = await HandoffAsync("recovery-ask-yes", RecoveryMode.AskBeforeSwitching, ApprovalDecision.Allow);
        Assert.Contains("Switch to another agent?", host.ApprovalTitles);
        Assert.Equal(1, host.ApprovalTitles.Count(title => title == "Switch to another agent?"));
        Assert.NotEmpty(next.Calls);
    }

    [Fact]
    public async Task Ask_before_switching_does_not_switch_on_no()
    {
        var (next, host, session) = await HandoffAsync("recovery-ask-no", RecoveryMode.AskBeforeSwitching, ApprovalDecision.Deny);
        Assert.Contains("Switch to another agent?", host.ApprovalTitles);
        Assert.Empty(next.Calls);
        Assert.Contains(session.Timeline, item => item.Text.Contains("declined", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preapproved_switches_without_asking()
    {
        var (next, host, _) = await HandoffAsync("recovery-preapproved", RecoveryMode.Preapproved, ApprovalDecision.Deny);
        Assert.DoesNotContain("Switch to another agent?", host.ApprovalTitles);
        Assert.NotEmpty(next.Calls);
    }

    [Fact]
    public async Task Stay_selected_never_switches_or_asks()
    {
        var (next, host, _) = await HandoffAsync("recovery-stay", RecoveryMode.StaySelected, ApprovalDecision.Allow);
        Assert.DoesNotContain("Switch to another agent?", host.ApprovalTitles);
        Assert.Empty(next.Calls);
    }
}
