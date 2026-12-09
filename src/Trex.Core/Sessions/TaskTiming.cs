using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Trex.Core.Sessions;

/// <summary>Mutually exclusive observed request phases. Active includes provider and tool waits inside an invocation.</summary>
public enum TaskTimingPhase { Active, Waiting, Queue, Recovery, Paused, Orchestration }

/// <summary>Persisted measured request time. Process clock stamps never cross a serialization boundary.</summary>
public sealed class TaskTimingLedger
{
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset LastObservedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Dictionary<TaskTimingPhase, double> PhaseSeconds { get; set; } = [];
    public double RetainedSeconds { get; set; }
    public bool Resumed { get; set; }
    public bool Partial { get; set; }
    public TaskTimingPhase Phase { get; set; } = TaskTimingPhase.Orchestration;
    [JsonIgnore] public long? RunningStamp { get; set; }
}

public sealed record TaskTimingSnapshot(double? TotalElapsedSeconds, double MeasuredSeconds, double RetainedSeconds,
    IReadOnlyDictionary<TaskTimingPhase, double> PhaseSeconds, bool TimestampEstimate, bool Partial,
    bool Resumed, DateTimeOffset? CompletedAt, string Source);

/// <summary>One accounting owner for elapsed request time, observed phases, and retained session gaps.</summary>
public static class TaskTiming
{
    public static void Start(Session session, DateTimeOffset? now = null, long? timestamp = null)
    {
        lock (session)
        {
            var at = now ?? DateTimeOffset.UtcNow;
            if (session.Timing is { RunningStamp: not null, CompletedAt: null }) return;
            if (session.Timing is not { } ledger)
            {
                ledger = new() { StartedAt = session.CreatedAt, LastObservedAt = at };
                session.Timing = ledger;
                // A restored legacy session has no measured phase history.
                if (at > session.CreatedAt)
                {
                    ledger.RetainedSeconds = (at - session.CreatedAt).TotalSeconds;
                    ledger.Resumed = true;
                    ledger.Partial = true;
                }
            }
            else
            {
                var gap = (at - ledger.LastObservedAt).TotalSeconds;
                ledger.RetainedSeconds += Math.Max(0, gap);
                ledger.Partial |= gap < 0;
                ledger.Resumed = true;
            }
            ledger.CompletedAt = null;
            ledger.LastObservedAt = at;
            session.CurrentRequestStartedAt = at;
            session.RequestExemptBaselineSeconds = Safe(ledger.PhaseSeconds.GetValueOrDefault(TaskTimingPhase.Waiting)) + Safe(ledger.PhaseSeconds.GetValueOrDefault(TaskTimingPhase.Paused));
            ledger.Phase = TaskTimingPhase.Orchestration;
            ledger.RunningStamp = timestamp ?? Stopwatch.GetTimestamp();
        }
    }

    public static void Transition(Session session, TaskTimingPhase phase, DateTimeOffset? now = null, long? timestamp = null)
    {
        lock (session)
        {
            if (session.Timing is not { CompletedAt: null, RunningStamp: not null } ledger) return;
            Checkpoint(ledger, now ?? DateTimeOffset.UtcNow, timestamp ?? Stopwatch.GetTimestamp());
            ledger.Phase = phase;
        }
    }

    public static void Complete(Session session, DateTimeOffset? now = null, long? timestamp = null)
    {
        lock (session)
        {
            if (session.Timing is not { CompletedAt: null } ledger) return;
            var at = now ?? DateTimeOffset.UtcNow;
            Checkpoint(ledger, at, timestamp ?? Stopwatch.GetTimestamp());
            ledger.CompletedAt = at;
            ledger.RunningStamp = null;
        }
    }

    /// <summary>Snapshots also checkpoint live measurements so saving the session retains crash recovery evidence.</summary>
    public static TaskTimingSnapshot Build(Session session, DateTimeOffset? now = null, long? timestamp = null)
    {
        lock (session)
        {
            if (session.Timing is { } ledger)
            {
                if (ledger.CompletedAt is null && ledger.RunningStamp is not null)
                    Checkpoint(ledger, now ?? DateTimeOffset.UtcNow, timestamp ?? Stopwatch.GetTimestamp());
                var phases = Enum.GetValues<TaskTimingPhase>().ToDictionary(phase => phase,
                    phase => Safe(ledger.PhaseSeconds.GetValueOrDefault(phase)));
                var measured = phases.Values.Sum();
                var retained = Safe(ledger.RetainedSeconds);
                return new(measured + retained, measured, retained, phases, retained > 0,
                    ledger.Partial || ledger.CompletedAt is null && ledger.RunningStamp is null,
                    ledger.Resumed, ledger.CompletedAt, retained > 0 ? "Measured phases with estimated retained gap" : "Monotonic request phases");
            }
            double? elapsed = null;
            var estimate = true;
            if (session.Outcome is { ElapsedSource: "Monotonic request" } outcome && double.IsFinite(outcome.Seconds) && outcome.Seconds >= 0)
            { elapsed = outcome.Seconds; estimate = false; }
            var completed = session.CompletedAt ?? session.Events.LastOrDefault(item => item.Kind == RuntimeEventKind.TaskCompleted)?.At;
            if (elapsed is null && completed is { } end && end >= session.CreatedAt) elapsed = (end - session.CreatedAt).TotalSeconds;
            return new(elapsed, 0, 0, new Dictionary<TaskTimingPhase, double>(), estimate, true,
                session.Outcome?.ElapsedSource.Contains("resume", StringComparison.OrdinalIgnoreCase) == true, completed,
                estimate ? "Legacy timestamp estimate; phase breakdown unavailable" : "Legacy monotonic elapsed; phase breakdown unavailable");
        }
    }

    private static void Checkpoint(TaskTimingLedger ledger, DateTimeOffset at, long timestamp)
    {
        if (ledger.RunningStamp is not { } previous) return;
        var seconds = Stopwatch.GetElapsedTime(previous, timestamp).TotalSeconds;
        if (!double.IsFinite(seconds) || seconds < 0) { seconds = 0; ledger.Partial = true; }
        ledger.PhaseSeconds[ledger.Phase] = Safe(ledger.PhaseSeconds.GetValueOrDefault(ledger.Phase)) + seconds;
        ledger.LastObservedAt = at;
        ledger.RunningStamp = timestamp;
    }

    private static double Safe(double value) => double.IsFinite(value) && value >= 0 ? value : 0;
}
