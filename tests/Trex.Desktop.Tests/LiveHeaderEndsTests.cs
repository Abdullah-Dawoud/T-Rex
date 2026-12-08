using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 217: the live header vanished when a run finished with its review skipped or failed, because the label came
/// from an allow-list of phase names that did not include the review variants. The header always says how the run ended.
/// </summary>
public sealed class LiveHeaderEndsTests
{
    [Theory]
    [InlineData("Review needed")]
    [InlineData("Review Failed")]
    [InlineData("Failed")]
    public void A_finished_run_always_says_how_it_ended(string phase)
    {
        var state = LiveHeaderState.From(running: false, stalled: false, phase: phase, doneIn: "3m 12s");
        // Finding 235: a run that did not deliver a result says "Stopped after", never "Done".
        Assert.Equal("Stopped after 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
        Assert.False(state.StopVisible);
    }

    [Theory]
    [InlineData("Finished")]
    [InlineData("Completed")]
    [InlineData("Output Ready")]
    [InlineData("Finished · Review skipped")]
    [InlineData("Finished · Review failed")]
    [InlineData("Finished · Review incomplete")]
    public void A_delivered_result_is_finished_and_green(string phase)
    {
        var state = LiveHeaderState.From(false, false, phase, "3m 12s", reviewClean: true);
        Assert.Equal("Finished in 3m 12s", state.Label);
        Assert.Equal("SuccessBrush", state.DotBrush);
    }

    [Fact]
    public void A_delivered_result_whose_review_did_not_pass_is_not_green()
    {
        // The colour reads what the review did, not the word: a delivered result with a failed review is not a clean finish.
        var state = LiveHeaderState.From(false, false, "Finished · Review failed", "3m 12s", reviewClean: false);
        Assert.Equal("Finished in 3m 12s", state.Label);
        Assert.Equal("WarningBrush", state.DotBrush);
    }

    [Fact]
    public void A_run_still_working_and_a_run_with_no_ending_are_unchanged()
    {
        Assert.Equal("Working", LiveHeaderState.From(true, false, "", "").Label);
        Assert.Equal("Stalled", LiveHeaderState.From(true, true, "", "").Label);
        Assert.Equal("", LiveHeaderState.From(false, false, "Idle", "").Label);
    }
}
