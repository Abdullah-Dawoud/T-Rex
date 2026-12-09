using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Headless.XUnit;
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

    [Fact]
    public void The_header_and_the_stats_column_read_one_elapsed_value()
    {
        // The header and the column say the run's length in two shapes, and both must round the same way: at 6.6 s the
        // header read "7 s" while the column read "00:06", which is one value stated twice and disagreeing.
        var elapsed = TimeSpan.FromSeconds(6.6);
        Assert.Equal("6 s", LiveActivityHeader.Spoken(elapsed));
        Assert.Equal("00:06", HomeLiveView.ClockText(elapsed));
        // The boundary that made it visible: just under a minute.
        Assert.Equal("59 s", LiveActivityHeader.Spoken(TimeSpan.FromSeconds(59.6)));
        Assert.Equal("00:59", HomeLiveView.ClockText(TimeSpan.FromSeconds(59.6)));
        // The fixture is the shape the code documents: a run record's At is stamped when the run ENDED and its Seconds is the work, so a
        // request that started 6.6 s before that stamp reads 6.6 s. Adding the run's own Seconds on top of its end stamp read 13.2 s, which
        // is the double count this pins down.
        var started = new DateTimeOffset(2026, 12, 9, 17, 0, 0, TimeSpan.Zero);
        var session = new Session { Status = SessionStatus.Complete, CreatedAt = started, CurrentRequestStartedAt = started };
        session.Runs.Add(new() { RunId = "r", Agent = "Builder", At = started.AddSeconds(6.6), Seconds = 6.6 });
        var reported = HomeLiveProjection.Build(session, false).Usage.Elapsed;
        // A tolerance a hair either side of the work, because the span is carried in ticks: a double count reads 13.2 s, nowhere near this.
        Assert.InRange(reported.TotalSeconds, 6.59, 6.61);
        // The case that made the old shape wrong: an interrupted request restarts, and the restart stamp is not an end, so the figure stays
        // the work that was actually done instead of growing to the moment it was restarted.
        var crashed = new Session { Status = SessionStatus.Interrupted, CreatedAt = started, CurrentRequestStartedAt = started };
        crashed.Runs.Add(new() { RunId = "r", Agent = "Builder", At = started.AddSeconds(6.6), Seconds = 6.6 });
        crashed.Timing = new TaskTimingLedger { StartedAt = started, LastObservedAt = started.AddSeconds(6.6), CompletedAt = started.AddSeconds(60) };
        Assert.InRange(HomeLiveProjection.Build(crashed, false).Usage.Elapsed.TotalSeconds, 6.59, 6.61);
        // Whatever the projection hands back, the two surfaces render that one value the same way.
        Assert.Equal("6 s", LiveActivityHeader.Spoken(reported));
        Assert.Equal("00:06", HomeLiveView.ClockText(reported));
    }

    [Fact]
    public void The_quiet_line_says_what_the_agent_is_on_without_the_internal_label()
    {
        // The line reports the silence it measured and the last thing it heard. It does not say the agent is still working:
        // with no event, "still working" is a claim the app has no evidence for.
        var at = new DateTimeOffset(2026, 12, 9, 2, 41, 0, TimeSpan.FromHours(2));
        // The line shows the viewer's local time, which is the product's behaviour, so the expectation is this same instant rendered in
        // whatever zone the machine running the test is in. Pinning the +02:00 the fixture was written in made the test pass in Cairo and
        // fail on a UTC runner, which is a fact about the runner and not about the header.
        var local = at.ToLocalTime().ToString("HH:mm");
        // No duration in the sentence: the row above carries the run's clock, and two numbers for one wait read as a bug.
        Assert.Equal($"No update since {local}: Editing HomeLiveView.cs.", LiveActivityHeader.QuietLine("Editing HomeLiveView.cs", at));
        Assert.Equal($"No update since {local}: Running the tests.", LiveActivityHeader.QuietLine("Running the tests", at));
        Assert.Equal("No update.", LiveActivityHeader.QuietLine(""));
        // Without a time it names nothing rather than naming an event as if it were the newest one.
        Assert.Equal("No update.", LiveActivityHeader.QuietLine("Editing HomeLiveView.cs"));
        // The rendering itself is pinned on an instant built in this machine's own zone: 02:41 there renders as 02:41, zero-padded, so the
        // shape of the clock is still checked without assuming which zone the machine is in.
        var here = new DateTimeOffset(new DateTime(2026, 12, 9, 2, 41, 0, DateTimeKind.Local));
        Assert.Equal("No update since 02:41: Editing HomeLiveView.cs.", LiveActivityHeader.QuietLine("Editing HomeLiveView.cs", here));
        // Stalled: the line says nothing has come back from the agent instead of repeating that it is working.
        Assert.Equal($"Nothing has come back from OpenCode since {local}: Ran ls -la q3.txt.",
            LiveActivityHeader.QuietLine("Ran ls -la q3.txt", at, "OpenCode"));
    }

    [AvaloniaFact]
    public void The_step_counter_is_kept_for_a_finished_run_and_not_used_as_progress()
    {
        var workspace = new Workspace(new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(
            Path.Combine(Path.GetTempPath(), "live-counter-" + Guid.NewGuid().ToString("N")))), null);
        var header = new LiveActivityHeader(workspace);
        header.Apply(true, false, Trex.Core.Sessions.SessionStatus.Running, "", "Reading files", 12, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1));
        Assert.Equal("", header.CounterText);
        header.Apply(false, false, Trex.Core.Sessions.SessionStatus.Complete, "1m 02s", "", 12, TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal("12 steps", header.CounterText);
        workspace.Shutdown();
    }
}
