using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 217: the live header vanished when a run finished with its review skipped or failed, because the label came
/// from an allow-list of phase names. Finding 235: a run that did not deliver says "Failed after", never "Done", the word the Activity list already uses.
/// Finding 241: a run that was working was announced as "Stopped after 21s", because the header read a flag rather than
/// the run's status. It now has three states read from the status, and nothing else may produce "Stopped".
/// </summary>
public sealed class LiveHeaderEndsTests
{
    [Fact]
    public void A_finished_run_that_delivered_nothing_says_so_and_is_not_green()
    {
        var state = LiveHeaderState.From(SessionStatus.Failed, stalled: false, doneIn: "3m 12s");
        Assert.Equal("Not finished after 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
    }

    [Fact]
    public void A_delivered_result_is_finished_and_green()
    {
        var state = LiveHeaderState.From(SessionStatus.Complete, false, "3m 12s", reviewClean: true);
        Assert.Equal("Completed in 3m 12s", state.Label);
        Assert.Equal("SuccessBrush", state.DotBrush);
    }

    [Fact]
    public void A_delivered_result_whose_review_did_not_pass_is_not_green()
    {
        // The colour reads what the review did, not the word: a delivered result with a failed review is not a clean finish.
        var state = LiveHeaderState.From(SessionStatus.OutputReadyReviewIncomplete, false, "3m 12s", reviewClean: false);
        Assert.Equal("Completed in 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
    }

    [Fact]
    public void A_run_still_working_and_a_run_with_no_ending_are_unchanged()
    {
        Assert.Equal("Working", LiveHeaderState.From(SessionStatus.Running, false, "").Label);
        Assert.Equal("Stalled", LiveHeaderState.From(SessionStatus.Running, true, "").Label);
        Assert.Equal("", LiveHeaderState.From(null, false, "").Label);
    }

    [Fact]
    public void A_run_that_is_working_is_never_announced_as_stopped_even_with_a_duration_measured()
    {
        // The defect: a queued or working run, with elapsed time already in hand, read "Stopped after 21s" while the
        // panel beside it said "Working 00:20". The status decides the word; a measured duration cannot make a live run stopped.
        // Each active status says the word the rest of the screen says, and none of them says the run stopped. Asserted one by one: the
        // loop this replaces expected "Working" for all three, which hid that a paused run was being called working and left whatever a
        // stopping run says untested. The column beside the header names the same two states "Paused" and "Stopping" (HomePage.StatusLook).
        Assert.Equal("Working", LiveHeaderState.From(SessionStatus.Running, stalled: false, doneIn: "21s").Label);
        Assert.Equal("Paused", LiveHeaderState.From(SessionStatus.Paused, stalled: false, doneIn: "21s").Label);
        Assert.Equal("Stopping", LiveHeaderState.From(SessionStatus.Stopping, stalled: false, doneIn: "21s").Label);
        // A paused or stopping run is not working, so it does not animate and offers no sign that work is going on.
        Assert.False(LiveHeaderState.From(SessionStatus.Paused, stalled: false, doneIn: "21s").Animating);
        Assert.False(LiveHeaderState.From(SessionStatus.Stopping, stalled: false, doneIn: "21s").Animating);
        // A chat waiting on the person is not working, whatever duration is in hand: 51bfc04595 made both waiting states say what they
        // need and drop the Stop, which is the rule this same test was written for. It listed the waiting states as "Working" because
        // that was true before that commit.
        foreach (var (status, label) in new[] { (SessionStatus.WaitingForInput, "Needs your answer"), (SessionStatus.WaitingForApproval, "Needs your approval") })
        {
            var state = LiveHeaderState.From(status, stalled: false, doneIn: "21s");
            Assert.Equal(label, state.Label);
            }
    }

    [Fact]
    public void A_status_the_header_does_not_know_says_nothing_rather_than_saying_stopped()
    {
        // No default arm stands for "anything else ended": an unknown state is not knowing, not stopping.
        var state = LiveHeaderState.From((SessionStatus)999, stalled: false, doneIn: "21s");
        Assert.Equal("", state.Label);
    }
}
