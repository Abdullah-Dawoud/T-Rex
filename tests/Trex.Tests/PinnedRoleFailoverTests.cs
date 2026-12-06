using Trex.Core.Orchestration;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 57: IsPinnedDestination treated any agent whose model matched a pinned role's model as pinned, and the caller then turned
/// automatic failover off for it. A role that names an agent now pins that agent only.
/// </summary>
public sealed class PinnedRoleFailoverTests
{
    private static readonly DepartmentRole Pinned = new("reviewer", "Reviewer", "Reviews", RoleActivation.Always, AgentId: "codex", ModelId: "shared-model");

    [Fact]
    public void Two_agents_on_the_same_model_only_the_pinned_one_loses_failover()
    {
        Assert.True(RequestEngine.PinnedBy([Pinned], "codex", "shared-model", null));
        Assert.False(RequestEngine.PinnedBy([Pinned], "claude", "shared-model", null));
        Assert.False(RequestEngine.PinnedBy([Pinned], "claude", null, "shared-model"));
    }

    [Fact]
    public void A_disabled_role_pins_nothing_and_a_model_only_role_pins_by_model()
    {
        Assert.False(RequestEngine.PinnedBy([Pinned with { Enabled = false }], "codex", "shared-model", null));
        var modelOnly = Pinned with { AgentId = "" };
        Assert.True(RequestEngine.PinnedBy([modelOnly], "claude", "shared-model", null));
        Assert.False(RequestEngine.PinnedBy([modelOnly], "claude", "other-model", null));
    }
}
