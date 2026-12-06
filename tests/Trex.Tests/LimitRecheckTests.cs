using Trex.Core.Agents;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 68: a rate or usage limit without a provider reset time gets a bounded recheck time, the health reason says
/// when T-Rex tries again, and the agent is eligible once that time has passed.
/// </summary>
public sealed class LimitRecheckTests
{
    [Theory]
    [InlineData(AgentAvailabilityState.UsageExhausted, "usage_limit_reached")]
    [InlineData(AgentAvailabilityState.RateLimited, "rate_limit_exceeded")]
    public void A_limit_without_a_reset_time_is_rechecked_after_the_default_interval(AgentAvailabilityState state, string code)
    {
        using var box = new Sandbox("limit-recheck");
        var registry = new AgentRegistry(box.Platform, []);
        var before = DateTimeOffset.UtcNow;
        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new() { Outcome = RunOutcome.Failed, Reason = "limit", Failure = new(state, code) });

        var availability = registry.Availability("fixture");
        Assert.Equal(state, availability.State);
        Assert.NotNull(availability.RetryAfter);
        Assert.InRange(availability.RetryAfter!.Value, before + AgentRegistry.LimitRecheck, DateTimeOffset.UtcNow + AgentRegistry.LimitRecheck);

        var health = registry.Health("fixture");
        Assert.False(health.Healthy);
        Assert.Equal(availability.RetryAfter, health.RetryAfter);
        Assert.Contains("T-Rex tries again at", health.Reason);
    }

    [Fact]
    public async Task A_limit_whose_recheck_time_passed_no_longer_blocks_the_agent()
    {
        using var box = new Sandbox("limit-recheck-expired");
        var registry = new AgentRegistry(box.Platform, []);
        registry.BeginRun("fixture");
        registry.RegisterRunResult("fixture", new()
        {
            Outcome = RunOutcome.Failed, Reason = "limit",
            Failure = new(AgentAvailabilityState.UsageExhausted, "usage_limit_reached", DateTimeOffset.UtcNow.AddSeconds(-1)),
        });

        Assert.True(registry.Health("fixture").Healthy);
        Assert.True((await registry.EnsureHealthyAsync("fixture", default)).Healthy);
    }
}
