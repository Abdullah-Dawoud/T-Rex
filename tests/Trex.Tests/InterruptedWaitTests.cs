using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// A run cut while it sat on an approval prompt lost the person's wait: the session file had phase_seconds with active and orchestration only, and
/// no waiting key at all, so the card could not say they had waited. The open wait is closed at the interrupt moment and counted like any other.
/// </summary>
public sealed class InterruptedWaitTests
{
    private static Session RunningOnAPrompt()
    {
        var sent = DateTimeOffset.UtcNow.AddSeconds(-30);
        var session = new Session { Status = SessionStatus.Running, Request = "add a second line", CreatedAt = sent, OwnerPid = Environment.ProcessId };
        session.CurrentRequestStartedAt = sent;
        session.Timing = new TaskTimingLedger
        {
            StartedAt = sent, LastObservedAt = DateTimeOffset.UtcNow.AddSeconds(-6.6),
            Phase = TaskTimingPhase.Waiting,
            // The live stamp is where the current phase's clock started: 6.6 s of the person's time at the prompt.
            RunningStamp = System.Diagnostics.Stopwatch.GetTimestamp() - (long)(6.6 * System.Diagnostics.Stopwatch.Frequency),
            PhaseSeconds = new() { [TaskTimingPhase.Active] = 22.36, [TaskTimingPhase.Orchestration] = 1.0 },
        };
        return session;
    }

    [Fact]
    public void The_wait_open_when_a_run_is_cut_is_closed_and_recorded()
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "trex-interrupt-wait-" + Guid.NewGuid().ToString("N")));
        var session = RunningOnAPrompt();
        store.Save(session);
        Assert.True(store.MarkStopped(session));
        Assert.Equal(SessionStatus.Interrupted, session.Status);
        Assert.True(session.Timing!.PhaseSeconds.TryGetValue(TaskTimingPhase.Waiting, out var waited),
            "The wait that was open at the interrupt was dropped instead of closed.");
        Assert.InRange(waited, 6.0, 8.0);
        Assert.NotNull(session.Timing.CompletedAt);
    }

    [Fact]
    public void A_record_whose_process_is_gone_does_not_invent_waiting_time_from_the_wall_clock()
    {
        // Reloaded from disk the live stamp is gone (it is not persisted), so nothing may be added: the gap after the crash is not the person's wait.
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "trex-interrupt-wait-b-" + Guid.NewGuid().ToString("N")));
        var session = RunningOnAPrompt();
        session.OwnerPid = 2_000_000_000;
        session.Timing!.RunningStamp = null;
        store.Save(session);
        store.MarkStopped(session);
        Assert.False(session.Timing!.PhaseSeconds.TryGetValue(TaskTimingPhase.Waiting, out var waited) && waited > 8);
    }
}
