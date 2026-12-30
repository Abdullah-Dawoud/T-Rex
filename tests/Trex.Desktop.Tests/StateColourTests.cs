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
    [InlineData("StartFailed", false, ActivityOutcome.CouldNotStart, true)]
    [InlineData("Unverified", false, ActivityOutcome.ReviewNeeded, true)]
    [InlineData("Interrupted", false, ActivityOutcome.Interrupted, false)]
    [InlineData("OutputReadyReviewIncomplete", false, ActivityOutcome.OutputReadyReviewIncomplete, false)]
    [InlineData("Something new", false, ActivityOutcome.Recorded, false)]
    public void A_task_outcome_comes_from_its_state(string state, bool outputReady, ActivityOutcome outcome, bool attention)
    {
        var item = new RuntimeEvent { Kind = RuntimeEventKind.TaskCompleted, State = state, OutputReady = outputReady };
        Assert.Equal(outcome, ActivityProjection.Outcome(item));
        Assert.Equal(attention, ActivityProjection.NeedsAttention(item));
    }

    [Fact]
    public void Labels_come_from_the_closed_set_and_keep_their_detail()
    {
        // One word for the run, from the same four the header and the card use; the detail follows a separator.
        Assert.Equal("Completed", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Complete" }));
        Assert.Equal("Incomplete · needs a review", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Partial" }));
        Assert.Equal("Incomplete", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "" }));
        Assert.Equal("Not finished · could not start", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "StartFailed" }));
        // Only the person's own stop says "Stopped by you"; a run that ended without them is Incomplete.
        Assert.Equal("Stopped by you", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Cancelled" }));
        Assert.Equal("Incomplete", ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Interrupted" }));
    }
}
