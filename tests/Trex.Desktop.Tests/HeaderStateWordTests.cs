using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The run screen said two states at once: the column and Activity read "Paused" while the headline read "Working", because Paused is an active status
/// and the header's label had no case for it. A word the header does not know must never be replaced by a different word.
/// </summary>
public sealed class HeaderStateWordTests
{
    [Fact]
    public void A_paused_run_is_not_called_working()
    {
        var paused = LiveHeaderState.From(SessionStatus.Paused, stalled: false, doneIn: "");
        Assert.Equal("Paused", paused.Label);
        Assert.False(paused.Animating);
        Assert.NotEqual("Working", paused.Label);
    }

    [Fact]
    public void A_stopping_run_says_stopping_and_a_running_one_still_says_working()
    {
        Assert.Equal("Stopping", LiveHeaderState.From(SessionStatus.Stopping, stalled: false, doneIn: "").Label);
        var running = LiveHeaderState.From(SessionStatus.Running, stalled: false, doneIn: "");
        Assert.Equal("Working", running.Label);
        Assert.True(running.Animating);
    }

    [Fact]
    public void A_refused_approval_says_you_declined_and_only_a_real_stop_says_stopped_by_you()
    {
        // Both end Cancelled on the record. The tester pressed Deny only and every screen said "Stopped by you".
        Assert.Equal("You declined after 10 s", LiveHeaderState.From(SessionStatus.Cancelled, false, "10 s", declined: true).Label);
        Assert.Equal("Stopped by you after 10 s", LiveHeaderState.From(SessionStatus.Cancelled, false, "10 s").Label);
        var session = new Session { Status = SessionStatus.Cancelled, EndedByDenial = true };
        Assert.Equal("You declined", HomeLiveProjection.Build(session, false).State);
        session.EndedByDenial = false;
        Assert.Equal("Stopped by you", HomeLiveProjection.Build(session, false).State);
        Assert.Equal("You declined", ActivityProjection.OutcomeLabel(new RuntimeEvent { Kind = RuntimeEventKind.TaskCompleted, State = "Declined" }));
        Assert.Equal("Stopped by you", ActivityProjection.OutcomeLabel(new RuntimeEvent { Kind = RuntimeEventKind.TaskCompleted, State = "Cancelled" }));
        Assert.Equal("You declined", HomePage.StatusLook(SessionStatus.Cancelled, declined: true).Text);
    }
}
