using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>One rule decides what a blanket allowance (Full Access, --yes) may cover.</summary>
public sealed class ApprovalPolicyTests
{
    [Theory]
    [InlineData(ApprovalRisk.Unknown, true)]
    [InlineData(ApprovalRisk.ReadOnly, true)]
    [InlineData(ApprovalRisk.WorkspaceWrite, true)]
    [InlineData(ApprovalRisk.LocalExecution, true)]
    [InlineData(ApprovalRisk.Network, true)]
    [InlineData(ApprovalRisk.ExternalWrite, false)]
    [InlineData(ApprovalRisk.Sensitive, false)]
    [InlineData(ApprovalRisk.Destructive, false)]
    [InlineData(ApprovalRisk.Financial, false)]
    public void Only_routine_risk_classes_are_covered_by_a_blanket_allowance(ApprovalRisk risk, bool covered)
    {
        var request = new ApprovalRequest("Fixture", "Fixture detail", ["Fixture"]) { Risk = risk, Capability = "task-access:commands;" };
        Assert.Equal(covered, request.CoveredByBlanketAllowance);
        // Anything a blanket allowance may not cover can never be remembered either.
        Assert.Equal(covered, request.CanRemember);
    }

    [Fact]
    public void A_routine_request_without_a_declared_capability_is_covered_but_cannot_be_remembered()
    {
        var request = new ApprovalRequest("Fixture", "Fixture detail", ["Fixture"]) { Risk = ApprovalRisk.LocalExecution };
        Assert.True(request.CoveredByBlanketAllowance);
        Assert.False(request.CanRemember);
    }
}
