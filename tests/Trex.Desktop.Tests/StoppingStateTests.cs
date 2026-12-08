using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A stop the app cannot confirm was the worst state in the product: the screen kept claiming work was happening and the person could not
/// tell whether their press landed. These pin what the screen says and, just as important, what it refuses to say.
/// </summary>
public sealed class StoppingStateTests
{
    [Fact]
    public void A_stop_in_progress_is_shown_as_stopping_and_never_as_working()
    {
        var session = new Session { Status = SessionStatus.Stopping };
        Assert.True(SessionStatusText.IsActive(session.Status));

        var first = HomeLiveProjection.Build(session, live: true);
        Assert.Equal("Stopping", first.State);
        Assert.Equal("Stopping. Waiting for the agent to confirm.", first.Headline);
    }

    [Fact]
    public void After_the_window_the_words_say_what_is_known_and_what_is_not()
    {
        var session = new Session { Status = SessionStatus.Stopping };
        var late = HomeLiveProjection.Build(session, live: true, stopUnconfirmed: true);
        Assert.Equal("Still stopping. The agent has not confirmed, and its process may still be finishing.", late.Headline);
        // Still in flight: nothing is called stopped and no next step is offered, because the request has not ended.
        Assert.True(SessionStatusText.IsActive(session.Status));
        Assert.False(SessionStatusText.NeedsNextStep(session.Status));
    }

    [Fact]
    public void The_window_is_ten_seconds_and_starts_only_when_a_stop_is_asked_for()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(Workspace.StopUnconfirmedAfter(null, now));
        Assert.False(Workspace.StopUnconfirmedAfter(now.AddSeconds(-9), now));
        Assert.True(Workspace.StopUnconfirmedAfter(now.AddSeconds(-10), now));
        Assert.Equal(TimeSpan.FromSeconds(10), Workspace.StopConfirmWindow);
    }

    [Fact]
    public void An_unanswered_approval_expires_after_thirty_minutes_with_a_reason_that_says_nothing_ran()
    {
        // An approval nobody answers is invisible to the stall watchdog and to the elapsed budget, so this limit is the only thing that stops
        // a request waiting forever. The words say what did not happen and what to do next.
        Assert.Equal(TimeSpan.FromMinutes(30), Workspace.ApprovalWaitLimit);
        var reason = Workspace.ApprovalExpiredReason;
        Assert.Contains("30 minutes", reason, StringComparison.Ordinal);
        Assert.Contains("Nothing ran", reason, StringComparison.Ordinal);
        Assert.Contains("Ask again", reason, StringComparison.Ordinal);
    }
}
