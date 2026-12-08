using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The findings about the live header telling a person something false about work that is running.
/// </summary>
public sealed class LiveHeaderTruthTests
{
    [Fact]
    public void An_approval_from_another_chat_is_named_as_such_and_not_counted_here()
    {
        Assert.Equal("Needs your approval", HomeLiveView.ApprovalLine(mine: 1, elsewhere: 2, question: false));
        Assert.Equal("Needs your approval in another chat", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 2, question: false));
        Assert.Equal("Reply to the question below to continue.", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 0, question: true));
        Assert.Equal("", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 0, question: false));
    }

    [Fact]
    public void Silence_is_only_a_stall_when_the_engine_would_stop_the_call()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), LiveActivityClock.StallAfter(10));
        // Zero is the setting for "no silence limit", so the header must never call that a stall.
        Assert.Equal(TimeSpan.MaxValue, LiveActivityClock.StallAfter(0));

        var clock = new LiveActivityClock { QuietAfter = LiveActivityClock.StallAfter(10) };
        var start = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
        clock.Work(true, start);
        clock.Work(true, start.AddMinutes(5));
        Assert.False(clock.Stalled);
        clock.Work(true, start.AddMinutes(11));
        Assert.True(clock.Stalled);
    }
}
