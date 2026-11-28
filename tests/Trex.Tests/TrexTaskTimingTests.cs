using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexTaskTimingTests
{
    private static readonly DateTimeOffset Origin = new(2026, 10, 30, 10, 0, 0, TimeSpan.Zero);
    private static long Stamp(int seconds) => (long)seconds * Stopwatch.Frequency;

    [Theory]
    [InlineData("Complete")]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    public void Request_phases_account_for_waits_recovery_and_orchestration(string status)
    {
        var session = new Session { CreatedAt = Origin, Status = Enum.Parse<SessionStatus>(status) };
        TaskTiming.Start(session, Origin, Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Queue, Origin.AddSeconds(2), Stamp(2));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(5), Stamp(5));
        TaskTiming.Transition(session, TaskTimingPhase.Waiting, Origin.AddSeconds(15), Stamp(15));
        TaskTiming.Transition(session, TaskTimingPhase.Recovery, Origin.AddSeconds(35), Stamp(35));
        TaskTiming.Transition(session, TaskTimingPhase.Paused, Origin.AddSeconds(40), Stamp(40));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(50), Stamp(50));
        TaskTiming.Complete(session, Origin.AddSeconds(60), Stamp(60));
        var result = TaskTiming.Build(session);
        Assert.Equal(60, result.TotalElapsedSeconds);
        Assert.Equal(20, result.PhaseSeconds[TaskTimingPhase.Active]);
        Assert.Equal(20, result.PhaseSeconds[TaskTimingPhase.Waiting]);
        Assert.Equal(5, result.PhaseSeconds[TaskTimingPhase.Recovery]);
        Assert.Equal(10, result.PhaseSeconds[TaskTimingPhase.Paused]);
        Assert.Equal(3, result.PhaseSeconds[TaskTimingPhase.Queue]);
        Assert.Equal(2, result.PhaseSeconds[TaskTimingPhase.Orchestration]);
        Assert.False(result.Partial); Assert.False(result.TimestampEstimate);
        Assert.Equal(Origin.AddSeconds(60), result.CompletedAt);
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    public void Parallel_invocation_sums_never_define_wall_elapsed(int agents, int summedActive)
    {
        var session = new Session { CreatedAt = Origin };
        for (var index = 0; index < agents; index++) session.Runs.Add(new() { Agent = "Agent " + index, Seconds = 10 });
        TaskTiming.Start(session, Origin, Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin, Stamp(0));
        TaskTiming.Complete(session, Origin.AddSeconds(10), Stamp(10));
        Assert.Equal(summedActive, session.Runs.Sum(run => run.Seconds));
        Assert.Equal(10, TaskTiming.Build(session).TotalElapsedSeconds);
    }

    [Fact]
    public void Sequential_handoffs_and_retries_preserve_all_elapsed_time()
    {
        var session = new Session { CreatedAt = Origin };
        TaskTiming.Start(session, Origin, Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin, Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Recovery, Origin.AddSeconds(10), Stamp(10));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(15), Stamp(15));
        TaskTiming.Complete(session, Origin.AddSeconds(25), Stamp(25));
        var result = TaskTiming.Build(session);
        Assert.Equal(25, result.TotalElapsedSeconds);
        Assert.Equal(20, result.PhaseSeconds[TaskTimingPhase.Active]);
        Assert.Equal(5, result.PhaseSeconds[TaskTimingPhase.Recovery]);
    }

    [Fact]
    public void Resume_separates_offline_gap_and_does_not_reuse_old_process_clock()
    {
        var session = new Session { CreatedAt = Origin };
        TaskTiming.Start(session, Origin, Stamp(100));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(5), Stamp(105));
        TaskTiming.Build(session, Origin.AddSeconds(15), Stamp(115));
        var saved = JsonSerializer.Serialize(session.Timing);
        Assert.DoesNotContain("RunningStamp", saved);
        session.Timing = JsonSerializer.Deserialize<TaskTimingLedger>(saved);
        Assert.Null(session.Timing!.RunningStamp);
        TaskTiming.Start(session, Origin.AddSeconds(75), Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(80), Stamp(5));
        TaskTiming.Complete(session, Origin.AddSeconds(90), Stamp(15));
        var result = TaskTiming.Build(session);
        Assert.Equal(90, result.TotalElapsedSeconds);
        Assert.Equal(30, result.MeasuredSeconds);
        Assert.Equal(60, result.RetainedSeconds);
        Assert.Equal(20, result.PhaseSeconds[TaskTimingPhase.Active]);
        Assert.True(result.Resumed); Assert.True(result.TimestampEstimate);
    }

    [Fact]
    public void Wall_clock_reversal_does_not_reduce_monotonic_measurement()
    {
        var session = new Session { CreatedAt = Origin };
        TaskTiming.Start(session, Origin, Stamp(0));
        TaskTiming.Complete(session, Origin.AddHours(-1), Stamp(12));
        Assert.Equal(12, TaskTiming.Build(session).TotalElapsedSeconds);
    }

    [Fact]
    public void Legacy_elapsed_preserves_provenance_and_does_not_guess_phase_time()
    {
        var session = new Session { CreatedAt = Origin, CompletedAt = Origin.AddHours(1),
            Outcome = new() { Seconds = 10, ElapsedSource = "Timestamp estimate after resume" } };
        var result = TaskTiming.Build(session);
        Assert.Equal(3600, result.TotalElapsedSeconds);
        Assert.Empty(result.PhaseSeconds); Assert.True(result.TimestampEstimate);
        Assert.True(result.Partial); Assert.True(result.Resumed);
        session.Outcome.ElapsedSource = "Monotonic request";
        result = TaskTiming.Build(session);
        Assert.Equal(10, result.TotalElapsedSeconds); Assert.False(result.TimestampEstimate);
    }

    [Fact]
    public void Actual_session_store_preserves_ledger_and_marks_unfinished_restore_partial()
    {
        using var box = new Sandbox("timing-store");
        var session = new Session { CreatedAt = Origin };
        TaskTiming.Start(session, Origin, Stamp(0));
        TaskTiming.Transition(session, TaskTimingPhase.Active, Origin.AddSeconds(3), Stamp(3));
        TaskTiming.Build(session, Origin.AddSeconds(10), Stamp(10));
        var store = new SessionStore(Path.Combine(box.Home, "sessions"));
        Assert.True(store.Save(session));
        var restored = Assert.IsType<Session>(store.Load(session.Id));
        Assert.Null(restored.Timing!.RunningStamp);
        var partial = TaskTiming.Build(restored);
        Assert.True(partial.Partial); Assert.Equal(10, partial.TotalElapsedSeconds);
        TaskTiming.Start(restored, Origin.AddSeconds(30), Stamp(0));
        TaskTiming.Complete(restored, Origin.AddSeconds(35), Stamp(5));
        Assert.Equal(35, TaskTiming.Build(restored).TotalElapsedSeconds);
    }
}
