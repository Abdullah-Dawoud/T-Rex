using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>RequestOptions carries no switch the engine never reads.</summary>
public sealed class RequestOptionsContractTests
{
    [Fact]
    public void Failover_is_controlled_by_MaxAutoFallbacks_only()
    {
        // Work order item 62: RequestOptions.AutoFailover was assigned and never read; a caller setting it alone got no failover.
        Assert.Null(typeof(RequestOptions).GetProperty("AutoFailover"));
        Assert.NotNull(typeof(RequestOptions).GetProperty(nameof(RequestOptions.MaxAutoFallbacks)));
    }

    [Fact]
    public void The_unread_SkillsChosen_switch_is_gone()
    {
        // Work order item 63: RequestOptions.SkillsChosen was assigned and never read.
        Assert.Null(typeof(RequestOptions).GetProperty("SkillsChosen"));
    }
}
