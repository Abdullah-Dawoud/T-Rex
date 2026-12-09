using Trex.Core.Connections;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 163: the Tools hub chose danger or warning by searching the status text
/// for "failed" or "repair", and the activity view chose its icons by comparing
/// outcome labels. Rewording a label changed the colour.
/// </summary>
public sealed class StateColourTests
{
    private static ToolRow Row(ToolStatus status, string text, bool failed) =>
        new("id", "Tool", "", ToolType.Skill, "origin", status, text, true, true, [], [], "", "") { Failed = failed };

    [Fact]
    public void The_tool_card_colour_follows_the_failed_state_not_the_wording()
    {
        Assert.Equal(Tone.Danger, ConnectionsPage.StatusTone(Row(ToolStatus.Attention, "Something went wrong", failed: true)));
        Assert.Equal(Tone.Warning, ConnectionsPage.StatusTone(Row(ToolStatus.Attention, "Install failed, needs repair", failed: false)));
        Assert.Equal(Tone.Success, ConnectionsPage.StatusTone(Row(ToolStatus.Ready, "Failed", failed: false)));
        Assert.Equal(Tone.Warning, ConnectionsPage.StatusTone(Row(ToolStatus.NeedsSetup, "", failed: false)));
    }

    [Theory]
    [InlineData("Complete", false, ActivityOutcome.Completed, false)]
    [InlineData("CompleteWithFallback", true, ActivityOutcome.OutputReady, false)]
    [InlineData("Complete", true, ActivityOutcome.OutputReady, false)]
    [InlineData("Failed", false, ActivityOutcome.Failed, true)]
    // A request that never started is named for what it is: nothing ran, so the row does not say "Failed" or "Finished".
    [InlineData("StartFailed", false, ActivityOutcome.CouldNotStart, true)]
    [InlineData("Unverified", false, ActivityOutcome.ReviewNeeded, true)]
    [InlineData("Interrupted", false, ActivityOutcome.Stopped, false)]
    [InlineData("OutputReadyReviewIncomplete", false, ActivityOutcome.OutputReadyReviewIncomplete, false)]
    [InlineData("Something new", false, ActivityOutcome.Recorded, false)]
    public void A_task_outcome_comes_from_its_state(string state, bool outputReady, ActivityOutcome outcome, bool attention)
    {
        var item = new RuntimeEvent { Kind = RuntimeEventKind.TaskCompleted, State = state, OutputReady = outputReady };
        Assert.Equal(outcome, ActivityProjection.Outcome(item));
        Assert.Equal(attention, ActivityProjection.NeedsAttention(item));
    }

    [Fact]
    public void Labels_are_unchanged()
    {
        Assert.Equal("Finished", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Complete" }));
        // "Needs a review" follows the app's "Needs verification" and "Needs sign-in"; the state did not change.
        Assert.Equal("Needs a review", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Partial" }));
        // "No result recorded" says the same thing without the noun "outcome" standing in for a result.
        Assert.Equal("No result recorded", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "" }));
        Assert.Equal("Could not start", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "StartFailed" }));
    }
}
