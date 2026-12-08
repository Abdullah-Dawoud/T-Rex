using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 217: the live header vanished when a run finished with its review skipped or failed, because the label came
/// from an allow-list of phase names. The header now reads whether the run delivered a result, from the run's own status,
/// so a sentence it has never seen cannot turn a finished run into a stopped one. Finding 235: a run that did not deliver
/// says "Stopped after", never "Done".
/// </summary>
public sealed class LiveHeaderEndsTests
{
    [Fact]
    public void A_finished_run_that_delivered_nothing_says_so_and_is_not_green()
    {
        var state = LiveHeaderState.From(running: false, stalled: false, delivered: false, doneIn: "3m 12s");
        Assert.Equal("Stopped after 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
        Assert.False(state.StopVisible);
    }

    [Fact]
    public void A_delivered_result_is_finished_and_green()
    {
        var state = LiveHeaderState.From(false, false, true, "3m 12s", reviewClean: true);
        Assert.Equal("Finished in 3m 12s", state.Label);
        Assert.Equal("SuccessBrush", state.DotBrush);
    }

    [Fact]
    public void A_delivered_result_whose_review_did_not_pass_is_not_green()
    {
        // The colour reads what the review did, not the word: a delivered result with a failed review is not a clean finish.
        var state = LiveHeaderState.From(false, false, true, "3m 12s", reviewClean: false);
        Assert.Equal("Finished in 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
    }

    [Fact]
    public void A_run_still_working_and_a_run_with_no_ending_are_unchanged()
    {
        Assert.Equal("Working", LiveHeaderState.From(true, false, false, "").Label);
        Assert.Equal("Stalled", LiveHeaderState.From(true, true, false, "").Label);
        Assert.Equal("", LiveHeaderState.From(false, false, false, "").Label);
    }
}
