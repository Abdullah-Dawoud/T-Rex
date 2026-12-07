using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 99: the configuration check used to filter the team switched an agent to its backup model and logged a fallback,
/// even for an agent that was never dispatched. The check is now side-effect free; the switch happens when the agent is called.
/// </summary>
public sealed class ConfigurationFilterTests
{
    [Fact]
    public async Task Filtering_the_team_does_not_switch_or_log_a_model_for_an_agent_that_is_never_dispatched()
    {
        using var box = new Sandbox("configuration-filter");
        var lead = new TrexRecoveryPolicyTests.RecoveryAdapter("lead", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "The answer." });
        var idle = new TrexRecoveryPolicyTests.RecoveryAdapter("idle", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Not called." });
        var a = new TeamMember(lead, null, null, true, PrivacyKind.Local);
        var b = new TeamMember(idle, "retired-model", null, true, PrivacyKind.Local) { ModelConfigurationProblem = "The model retired-model is not available." };
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Tidy the readme.", Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            Members = [a, b], Leader = a, BackupModels = new Dictionary<string, string> { ["idle"] = "backup-model" },
            Recovery = new() { Mode = RecoveryMode.StaySelected } }, new AgentRegistry(box.Platform, [lead, idle]), new ScriptedHost());

        var session = await engine.RunAsync(default);

        Assert.Empty(idle.Calls);
        Assert.DoesNotContain(session.Timeline, item => item.Text.Contains("backup model", StringComparison.Ordinal));
    }
}
