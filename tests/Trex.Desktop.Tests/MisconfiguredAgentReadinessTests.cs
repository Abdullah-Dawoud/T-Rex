using Trex.Core.Agents;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 65: after a run fails with AdapterConfigurationError the agent card leaves InstalledReady.
/// </summary>
public sealed class MisconfiguredAgentReadinessTests
{
    private static readonly AuthCheck SignedIn = new(AuthState.SignedIn);

    [Fact]
    public void A_signed_in_agent_with_a_successful_run_is_ready() =>
        Assert.Equal(AgentReadiness.InstalledReady,
            Workspace.DecideReadiness(AgentStatus.Supported, SignedIn, AgentAvailabilityState.Healthy, hasSuccessfulRun: true, () => false));

    [Fact]
    public void An_adapter_configuration_failure_shows_the_agent_as_not_working() =>
        Assert.Equal(AgentReadiness.InstalledBroken,
            Workspace.DecideReadiness(AgentStatus.Supported, SignedIn, AgentAvailabilityState.AdapterConfigurationError, hasSuccessfulRun: false, () => false));

    [Fact]
    public void A_sign_in_signal_still_wins() =>
        Assert.Equal(AgentReadiness.InstalledAuthRequired,
            Workspace.DecideReadiness(AgentStatus.Supported, null, AgentAvailabilityState.AuthenticationRequired, hasSuccessfulRun: false, () => false));
}
