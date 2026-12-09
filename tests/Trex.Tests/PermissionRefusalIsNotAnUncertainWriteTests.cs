using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A tool the agent was refused never ran. Treating that as a possible write is what left a conversation unable to run again: the
/// checkpoint blocked every later message, and the only offered ways on needed a read-only-capable agent.
/// </summary>
public sealed class PermissionRefusalIsNotAnUncertainWriteTests
{
    [Fact]
    public void A_refused_permission_before_any_work_is_a_refusal_before_work()
    {
        var result = new AgentRunResult
        {
            Outcome = RunOutcome.Failed,
            SideEffectsPossible = false,
            Failure = new ProviderFailure(AgentAvailabilityState.PermissionBlocked, "provider_permission_unanswered"),
        };

        Assert.True(RequestEngine.ProviderRefusedBeforeWork(result));
    }

    [Fact]
    public void A_refusal_after_a_tool_ran_is_still_a_possible_write()
    {
        var result = new AgentRunResult
        {
            Outcome = RunOutcome.Failed,
            SideEffectsPossible = true,
            Failure = new ProviderFailure(AgentAvailabilityState.PermissionBlocked, "provider_permission_unanswered"),
        };

        Assert.False(RequestEngine.ProviderRefusedBeforeWork(result));
    }
}
