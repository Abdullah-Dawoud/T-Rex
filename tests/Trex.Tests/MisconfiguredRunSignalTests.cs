using Trex.Core.Agents;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 65: a run that fails with AdapterConfigurationError or PermissionBlocked replaces the earlier Healthy
/// signal, so the agent is no longer treated as proven by a successful run. Neither failure starts a cooldown.
/// </summary>
public sealed class MisconfiguredRunSignalTests
{
    [Theory]
    [InlineData(AgentAvailabilityState.AdapterConfigurationError, "model_not_found")]
    [InlineData(AgentAvailabilityState.PermissionBlocked, "native_command_permission_denied")]
    public void A_configuration_or_permission_failure_replaces_the_healthy_signal(AgentAvailabilityState state, string code)
    {
        using var box = new Sandbox("misconfigured-run");
        var registry = new AgentRegistry(box.Platform, []);
        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Ok, Text = "done" });
        Assert.True(registry.HasSuccessfulRun("fixture"));

        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Failed, Reason = "fixture failure", Failure = new(state, code) });

        Assert.False(registry.HasSuccessfulRun("fixture"));
        Assert.Equal(state, registry.Availability("fixture").State);
        Assert.True(registry.Health("fixture").Healthy);
        Assert.False(registry.RecentlyFailed("fixture"));

        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Ok, Text = "done" });
        Assert.True(registry.HasSuccessfulRun("fixture"));
    }

    [Fact]
    public void A_cancelled_run_keeps_the_previous_signal()
    {
        using var box = new Sandbox("misconfigured-run-cancel");
        var registry = new AgentRegistry(box.Platform, []);
        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Ok, Text = "done" });
        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Cancelled });
        Assert.True(registry.HasSuccessfulRun("fixture"));
    }
}
