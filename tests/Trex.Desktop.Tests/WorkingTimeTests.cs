using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A run that took 17 seconds of work and 5 minutes of the person deciding read "Completed in 5 min 50 s" in the header and "Finished 05:50" in the
/// column: a person concludes the machine took six minutes to write one line. The displayed duration is working time (the ledger's Waiting and Paused
/// phases are out of it), and one value feeds the header, the column and the disclosure.
/// </summary>
public sealed class WorkingTimeTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 9, 5, 0, 0, TimeSpan.Zero);

    private static Session Approved()
    {
        var session = new Session { CreatedAt = Sent };
        session.Runs.Add(new RunRecord { At = Sent.AddSeconds(350), Seconds = 350 }); // At is when the record is written: the run's end
        session.Timing = new TaskTimingLedger { StartedAt = Sent, LastObservedAt = Sent.AddSeconds(350), CompletedAt = Sent.AddSeconds(350),
            PhaseSeconds = new() { [TaskTimingPhase.Active] = 17, [TaskTimingPhase.Waiting] = 333 } };
        return session;
    }

    [Fact]
    public void Time_spent_waiting_on_the_person_is_not_in_the_duration()
    {
        var usage = HomeLiveProjection.RequestUsage(Approved(), Sent.AddSeconds(400));
        Assert.Equal(17, usage.Elapsed.TotalSeconds, 0.5);
        Assert.Equal(333, usage.Waited.TotalSeconds, 0.5);
    }

    [Fact]
    public void The_header_and_the_column_read_the_same_working_value()
    {
        var session = Approved();
        var snapshot = HomeLiveProjection.Build(session, false);
        Assert.Equal(HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(400)).Elapsed, snapshot.Usage.Elapsed);
        // The header's "Completed in" comes from that Usage.Elapsed (LiveActivityHeader._doneIn), not from a second clock.
        Assert.Equal(17, snapshot.Usage.Elapsed.TotalSeconds, 0.5);
    }

    [Fact]
    public void A_later_request_does_not_lose_working_time_to_an_earlier_requests_wait()
    {
        // Driven through the real ledger calls (Start, Transition, Complete) with explicit clocks. Request one waits 300 s on the person; request two,
        // in the same chat, works 20 s and never waits. The ledger is per chat, so without a per-request baseline request two would subtract 300 s.
        long Tick(double seconds) => (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
        var session = new Session { CreatedAt = Sent };
        TaskTiming.Start(session, Sent, Tick(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Sent, Tick(0));
        TaskTiming.Transition(session, TaskTimingPhase.Waiting, Sent.AddSeconds(10), Tick(10));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Sent.AddSeconds(310), Tick(310));
        TaskTiming.Complete(session, Sent.AddSeconds(320), Tick(320));
        session.Runs.Add(new RunRecord { At = Sent.AddSeconds(320), Seconds = 320 });
        var first = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(330));
        Assert.Equal(20, first.Elapsed.TotalSeconds, 0.5);
        Assert.Equal(300, first.Waited.TotalSeconds, 0.5);

        var second = Sent.AddSeconds(1000);
        TaskTiming.Start(session, second, Tick(1000));
        TaskTiming.Transition(session, TaskTimingPhase.Active, second, Tick(1000));
        TaskTiming.Complete(session, second.AddSeconds(20), Tick(1020));
        session.Runs.Add(new RunRecord { At = second.AddSeconds(20), Seconds = 20 });
        var usage = HomeLiveProjection.RequestUsage(session, second.AddSeconds(30));
        Assert.Equal(20, usage.Elapsed.TotalSeconds, 0.5);
        Assert.Equal(0, usage.Waited.TotalSeconds, 0.5);
    }

    [Fact]
    public async Task Waited_on_you_counts_up_while_the_run_is_parked_on_the_person()
    {
        // Real clocks: the ledger is live (running stamp set) and in the Waiting phase, so each read checkpoints the time so far. The column's own
        // tick re-reads this once a second; it must also be running while the run waits (pinned below), or the figure freezes at the first draw.
        var session = new Session { CreatedAt = DateTimeOffset.UtcNow };
        TaskTiming.Start(session);
        TaskTiming.Transition(session, TaskTimingPhase.Waiting);
        var first = HomeLiveProjection.RequestUsage(session, DateTimeOffset.UtcNow).Waited;
        await Task.Delay(1300);
        var later = HomeLiveProjection.RequestUsage(session, DateTimeOffset.UtcNow).Waited;
        Assert.True(later - first >= TimeSpan.FromSeconds(1.0), $"first {first.TotalSeconds:0.00}s later {later.TotalSeconds:0.00}s");
    }

    [Fact]
    public void The_stats_column_keeps_its_tick_running_while_the_run_waits_on_the_person()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        var column = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Trex.Desktop", "Pages", "RunStatsColumn.cs"));
        Assert.Contains("if (_running || waitingOnPerson)", column);
    }

    [Fact]
    public void While_the_request_waits_the_clock_ends_now_and_not_at_the_last_finished_run()
    {
        // The tester's screen: an earlier run of the request ended after 16 s, then the next step asked for an approval. At 28 s of waiting the
        // column read 00:16 and at 88 s it still read 00:16, because the request's end was taken as that earlier run's end and the waited figure
        // was capped by it. Here the ledger holds 80 s of Waiting and is still live; the request is 88 s old.
        var session = new Session { CreatedAt = Sent };
        session.CurrentRequestStartedAt = Sent;
        session.Runs.Add(new RunRecord { At = Sent.AddSeconds(16), Seconds = 16 });
        session.Timing = new TaskTimingLedger { StartedAt = Sent, LastObservedAt = Sent, Phase = TaskTimingPhase.Waiting,
            RunningStamp = System.Diagnostics.Stopwatch.GetTimestamp(), PhaseSeconds = new() { [TaskTimingPhase.Active] = 8, [TaskTimingPhase.Waiting] = 80 } };
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(88));
        Assert.Equal(80, usage.Waited.TotalSeconds, 1.0);
        Assert.Equal(8, usage.Elapsed.TotalSeconds, 1.0);
    }

    [Fact]
    public void A_stopped_chat_with_one_17_second_run_reads_17_seconds_not_34()
    {
        // The tester's interrupted chats read exactly double their working time (17.5 s showed 00:35, 15.7 s showed 00:31): RunRecord.At is stamped
        // when the record is written, at the run's end, and the clock added the run's Seconds on top of it.
        var session = new Session { CreatedAt = Sent, Status = SessionStatus.Interrupted };
        session.CurrentRequestStartedAt = Sent;
        session.Runs.Add(new RunRecord { At = Sent.AddSeconds(17.5), Seconds = 17.5 });
        session.Timing = new TaskTimingLedger { StartedAt = Sent, LastObservedAt = Sent.AddSeconds(17.5), PhaseSeconds = new() { [TaskTimingPhase.Active] = 17.5 } };
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddDays(1));
        Assert.Equal(17.5, usage.Elapsed.TotalSeconds, 0.2);
    }

    [Fact]
    public void A_run_stopped_while_it_waited_on_an_approval_counts_the_whole_request_not_only_the_run_that_ended_first()
    {
        // The tester's stop: 10.4 s of work, then 32.6 s parked on the approval, then Stop. The run record was written when the run parked (10 s in);
        // the header read "Stopped by you after 0 s" and the column "Waited on you 00:10", because the request's end was taken from that record.
        long Tick(double seconds) => (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
        var session = new Session { CreatedAt = Sent, Status = SessionStatus.Cancelled };
        TaskTiming.Start(session, Sent, Tick(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Sent, Tick(0));
        TaskTiming.Transition(session, TaskTimingPhase.Waiting, Sent.AddSeconds(10.4), Tick(10.4));
        session.Runs.Add(new RunRecord { At = Sent.AddSeconds(10.4), Seconds = 10.4 });
        TaskTiming.Complete(session, Sent.AddSeconds(43), Tick(43));
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(60));
        Assert.Equal(10.4, usage.Elapsed.TotalSeconds, 0.5);
        Assert.Equal(32.6, usage.Waited.TotalSeconds, 0.5);
    }
}
