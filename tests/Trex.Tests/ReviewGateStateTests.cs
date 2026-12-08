using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Review item 5: the fresh sensitive review gate must not pass on the author's own word. A review by the agent that leads or did the work
/// hands on a self-checked state, so the status layer cannot present it as an independent review, and the work still continues.
/// </summary>
public sealed class ReviewGateStateTests
{
    [Fact]
    public void A_review_by_the_agent_that_did_the_work_is_self_checked_not_passed()
    {
        Assert.Equal(ReviewGate.SelfChecked, RequestEngine.GateFor(passed: true, independent: false));
        // The engine hands the state on; the status layer owns the wording.
        Assert.Equal("SelfChecked", ReviewStatus.SelfChecked);
    }

    [Fact]
    public void An_independent_review_that_passed_still_passes()
    {
        Assert.Equal(ReviewGate.Passed, RequestEngine.GateFor(passed: true, independent: true));
    }

    [Fact]
    public void A_review_that_did_not_pass_is_never_self_checked()
    {
        Assert.Equal(ReviewGate.Failed, RequestEngine.GateFor(passed: false, independent: false));
        Assert.Equal(ReviewGate.Failed, RequestEngine.GateFor(passed: false, independent: true));
    }
}
