using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly HashSet<string> _timingRuns = new(StringComparer.Ordinal);
    private int _timingQueued;
    private bool _timingRecovery;
    private int _timingInvocationApprovals;
    private int _timingDispatchApprovals;
    private int _timingLocalProduction;
    private readonly double _priorExemptSeconds;

    private static double ExemptSeconds(IReadOnlyDictionary<TaskTimingPhase, double> phases) =>
        phases.GetValueOrDefault(TaskTimingPhase.Waiting) + phases.GetValueOrDefault(TaskTimingPhase.Paused);

    public double ExecutionElapsedSeconds => Math.Max(0, LiveElapsedSeconds -
        Math.Max(0, ExemptSeconds(TaskTiming.Build(Session).PhaseSeconds) - _priorExemptSeconds));

    private TimeSpan ExecutionRemaining
    {
        get
        {
            var limit = (Session.ExecutionBudget ?? _options.Budget).MaximumElapsed;
            return limit == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : limit - TimeSpan.FromSeconds(ExecutionElapsedSeconds);
        }
    }

    private static string BudgetPhase(string purpose) => purpose switch
    {
        var value when value.StartsWith("planning", StringComparison.Ordinal) || value.StartsWith("plan repair", StringComparison.Ordinal) => "Planning",
        var value when value.Contains("review", StringComparison.OrdinalIgnoreCase) => "Review",
        _ => "",
    };

    private double StageSecondsRemaining(string stage, CollaborationBudget budget)
    {
        if (stage.Length == 0) return double.PositiveInfinity;
        var duration = stage == "Planning" ? budget.MaximumPlanning : budget.MaximumReview;
        if (duration == Timeout.InfiniteTimeSpan) return double.PositiveInfinity;
        var limit = duration.TotalSeconds;
        lock (Session)
            return limit - Session.Dispatches.Where(call => BudgetPhase(call.Purpose) == stage).Sum(call => call.ActiveSeconds);
    }

    private async Task EnforceElapsedBudgetAsync(PeriodicTimer timer, CancellationTokenSource deadline,
        double start, double stageSeconds, string stage, Action<string> stopStage)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(deadline.Token).ConfigureAwait(false))
            {
                if (ExecutionRemaining > TimeSpan.Zero)
                {
                    if (ExecutionElapsedSeconds - start < stageSeconds) continue;
                    stopStage(stage + " time limit reached.");
                    await deadline.CancelAsync().ConfigureAwait(false);
                    break;
                }
                lock (Session)
                    if (Session.BudgetExceededReason.Length == 0) Session.BudgetExceededReason = "Request elapsed-time budget exhausted.";
                await deadline.CancelAsync().ConfigureAwait(false);
                break;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task<ApprovalDecision> AwaitInvocationApprovalAsync(ApprovalRequest request, CancellationToken token, bool beforeDispatch = false)
    {
        lock (Session) { if (beforeDispatch) _timingDispatchApprovals++; else _timingInvocationApprovals++; RefreshTimingPhase(); }
        try { return await _host.RequestApprovalAsync(request, token).ConfigureAwait(false); }
        finally { lock (Session) { if (beforeDispatch) _timingDispatchApprovals--; else _timingInvocationApprovals--; RefreshTimingPhase(); } }
    }

    private async Task ObserveInactivityAsync(PeriodicTimer timer, string agent, string taskId, string runId,
        Func<long> lastActivity, CancellationToken token)
    {
        long reported = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (Session)
                    if (Session.Status != SessionStatus.Running || _timingInvocationApprovals > 0) continue;
                var stamp = lastActivity();
                var quiet = System.Diagnostics.Stopwatch.GetElapsedTime(stamp);
                if (stamp == reported || quiet < TimeSpan.FromMinutes(2)) continue;
                reported = stamp;
                Emit(new() { Kind = RuntimeEventKind.Status, Agent = agent, TaskId = taskId, RunId = runId,
                    Title = "Provider has been quiet", Detail = "No provider activity has been reported recently. The invocation is still pending.",
                    NativeType = "provider_inactivity", Seconds = quiet.TotalSeconds });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>
    /// Stops a call that has gone completely silent. A render that never finishes or a command waiting on input shows up as
    /// no events at all; waiting forever costs hours and tokens. The caller turns the stop into a failed, fallback-eligible
    /// call so recovery continues from the files already on disk.
    /// </summary>
    private async Task StopOnStallAsync(PeriodicTimer timer, string agent, string taskId, string runId,
        Func<long> lastActivity, Action<TimeSpan> stalled, CancellationTokenSource stop, CancellationToken token)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (Session)
                    if (Session.Status != SessionStatus.Running || _timingInvocationApprovals > 0) continue;
                var quiet = System.Diagnostics.Stopwatch.GetElapsedTime(lastActivity());
                if (quiet < _options.StallLimit) continue;
                Emit(new() { Kind = RuntimeEventKind.Status, Agent = agent, TaskId = taskId, RunId = runId, State = "Failed",
                    Title = "Stopped a stalled call", NativeType = "provider_stalled", Seconds = quiet.TotalSeconds,
                    Detail = $"{agent} reported nothing for {quiet.TotalMinutes:0} minutes. T-Rex stopped the call; files already written are kept." });
                stalled(quiet);
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private void ObserveTiming(RuntimeEvent item)
    {
        lock (Session)
        {
            if (item.Kind == RuntimeEventKind.AgentStarted && item.RunId.Length > 0)
            { _timingRuns.Add(item.RunId); _timingRecovery = false; }
            if (item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error && item.ParentId == item.RunId)
                _timingRuns.Remove(item.RunId);
            if (item.Kind == RuntimeEventKind.Retry && item.Source == RuntimeEventSource.Trex) _timingRecovery = true;
            RefreshTimingPhase();
        }
    }

    // Phases partition request wall time. Parallel invocations occupy Active only once.
    // A global approval/input blocker takes precedence; provider-internal waits remain invocation time.
    private void RefreshTimingPhase() => TaskTiming.Transition(Session, Session.Status switch
    {
        SessionStatus.WaitingForInput or SessionStatus.WaitingForApproval when _timingRuns.Count == 0 => TaskTimingPhase.Waiting,
        _ when _timingInvocationApprovals > 0 && _timingInvocationApprovals >= _timingRuns.Count => TaskTimingPhase.Waiting,
        _ when _timingDispatchApprovals > 0 && _timingRuns.Count == 0 && _timingLocalProduction == 0 => TaskTimingPhase.Waiting,
        SessionStatus.Paused => TaskTimingPhase.Paused,
        _ when _timingRuns.Count > 0 || _timingLocalProduction > 0 => TaskTimingPhase.Active,
        _ when _timingRecovery => TaskTimingPhase.Recovery,
        _ when _timingQueued > 0 => TaskTimingPhase.Queue,
        _ => TaskTimingPhase.Orchestration,
    });
}
