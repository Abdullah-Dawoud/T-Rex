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

    // ------------------------------------------------------------------ categories: only external, irreversible and financial ask

    [Theory]
    [InlineData(ApprovalRisk.ReadOnly, false, ApprovalCategory.InternalReversible)]
    [InlineData(ApprovalRisk.WorkspaceWrite, true, ApprovalCategory.InternalReversible)]
    [InlineData(ApprovalRisk.WorkspaceWrite, false, ApprovalCategory.Irreversible)]
    [InlineData(ApprovalRisk.LocalExecution, true, ApprovalCategory.Irreversible)]
    [InlineData(ApprovalRisk.Destructive, true, ApprovalCategory.Irreversible)]
    [InlineData(ApprovalRisk.Unknown, true, ApprovalCategory.Irreversible)]
    [InlineData(ApprovalRisk.Network, false, ApprovalCategory.External)]
    [InlineData(ApprovalRisk.ExternalWrite, false, ApprovalCategory.External)]
    [InlineData(ApprovalRisk.Sensitive, true, ApprovalCategory.External)]
    [InlineData(ApprovalRisk.Financial, true, ApprovalCategory.Financial)]
    public void Every_risk_has_one_category(ApprovalRisk risk, bool canUndo, ApprovalCategory expected)
    {
        Assert.Equal(expected, ApprovalClassifier.Classify(risk, canUndo));
        var request = new ApprovalRequest("t", "d", []) { Risk = risk, CanUndo = canUndo };
        Assert.Equal(expected, request.Category);
        Assert.Equal(expected != ApprovalCategory.InternalReversible, request.NeedsPrompt);
    }

    [Fact]
    public void Every_action_kind_is_classified_and_only_the_last_three_categories_prompt()
    {
        foreach (var action in Enum.GetValues<ActionKind>())
        {
            var category = ApprovalClassifier.Classify(action, canUndo: false);
            Assert.Equal(category != ApprovalCategory.InternalReversible, ApprovalClassifier.Prompts(category));
        }
        Assert.Equal(ApprovalCategory.InternalReversible, ApprovalClassifier.Classify(ActionKind.ReadFiles, false));
        Assert.Equal(ApprovalCategory.InternalReversible, ApprovalClassifier.Classify(ActionKind.WriteFiles, true));
        Assert.Equal(ApprovalCategory.Irreversible, ApprovalClassifier.Classify(ActionKind.Destructive, true));
        Assert.Equal(ApprovalCategory.External, ApprovalClassifier.Classify(ActionKind.ExternalCommunication, true));
    }

    [Fact]
    public void Reversible_internal_work_runs_without_a_prompt_and_everything_else_still_asks()
    {
        var read = new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.ReadOnly };
        var undoableWrite = new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.WorkspaceWrite, CanUndo = true };
        Assert.Equal(HostApprovalPolicy.Outcome.InternalReversible, HostApprovalPolicy.Decide(read, false, false, false, false, []));
        Assert.Equal(HostApprovalPolicy.Outcome.InternalReversible, HostApprovalPolicy.Decide(undoableWrite, false, false, false, false, []));
        foreach (var risk in new[] { ApprovalRisk.Network, ApprovalRisk.ExternalWrite, ApprovalRisk.Sensitive, ApprovalRisk.Destructive, ApprovalRisk.Financial, ApprovalRisk.LocalExecution, ApprovalRisk.Unknown })
            Assert.Equal(HostApprovalPolicy.Outcome.Ask, HostApprovalPolicy.Decide(new ApprovalRequest("t", "d", []) { Risk = risk }, false, false, false, false, []));
        // An explicit ask-every-time rule is configuration and still wins.
        Assert.Equal(HostApprovalPolicy.Outcome.Ask, HostApprovalPolicy.Decide(read, askEveryTime: true, false, false, false, []));
    }

    [Fact]
    public void Only_an_explicit_allow_counts_so_an_unrecognised_decision_is_a_refusal()
    {
        Assert.True(ApprovalCoordinator.Allows(ApprovalDecision.Allow));
        Assert.True(ApprovalCoordinator.Allows(ApprovalDecision.AllowForSession));
        Assert.True(ApprovalCoordinator.Allows(ApprovalDecision.AllowAndTrust));
        Assert.False(ApprovalCoordinator.Allows(ApprovalDecision.Deny));
        // A host that reports anything else (a closed dialog, a value a later version adds) is not consent: work that changes files or runs a
        // command is refused, not run.
        Assert.False(ApprovalCoordinator.Allows((ApprovalDecision)99));
    }

    [Theory]
    [InlineData(0, ApprovalDecision.Allow)]
    [InlineData(1, ApprovalDecision.AllowAndTrust)]
    [InlineData(2, ApprovalDecision.Deny)]
    [InlineData(3, ApprovalDecision.AllowForSession)]
    [InlineData(7, ApprovalDecision.Deny)]
    [InlineData(-1, ApprovalDecision.Deny)]
    [InlineData(int.MaxValue, ApprovalDecision.Deny)]
    public void A_decision_read_back_from_storage_is_consent_only_when_it_is_a_known_value(int stored, ApprovalDecision expected)
    {
        // The enum's first value is Allow, so a number that no build wrote would otherwise read as a yes.
        Assert.Equal(expected, ApprovalCoordinator.FromStored(stored));
        Assert.Equal(expected == ApprovalDecision.Deny, !ApprovalCoordinator.Allows(ApprovalCoordinator.FromStored(stored)));
    }

    [Theory]
    [InlineData("Allow", ApprovalDecision.Allow)]
    [InlineData("AllowForSession", ApprovalDecision.AllowForSession)]
    [InlineData("Deny", ApprovalDecision.Deny)]
    [InlineData("7", ApprovalDecision.Deny)]
    [InlineData("maybe", ApprovalDecision.Deny)]
    [InlineData("", ApprovalDecision.Deny)]
    [InlineData(null, ApprovalDecision.Deny)]
    public void A_decision_read_back_from_text_is_consent_only_when_it_is_a_known_name(string? stored, ApprovalDecision expected) =>
        Assert.Equal(expected, ApprovalCoordinator.FromStored(stored));

    [Fact]
    public void A_decision_a_host_reports_that_is_not_a_known_value_is_a_refusal()
    {
        Assert.Equal(ApprovalDecision.Deny, ApprovalCoordinator.FromHost((ApprovalDecision)7));
        Assert.Equal(ApprovalDecision.Allow, ApprovalCoordinator.FromHost(ApprovalDecision.Allow));
    }

    [Fact]
    public void One_approval_object_carries_a_category_a_one_line_summary_and_the_exact_action()
    {
        var request = new ApprovalRequest("Allow connected tool action?", "long text", ["agent"]) { Risk = ApprovalRisk.Financial, Summary = "Agent calls shop/purchase", Payload = "shop/purchase" };
        Assert.Equal(ApprovalCategory.Financial, request.Category);
        Assert.Equal("Agent calls shop/purchase", request.OneLine);
        Assert.Equal("shop/purchase", request.ExactAction);
        var plain = new ApprovalRequest("Title only", "details", []) { Target = "C:/project" };
        Assert.Equal("Title only", plain.OneLine);
        Assert.Equal("C:/project", plain.ExactAction);
    }
}
