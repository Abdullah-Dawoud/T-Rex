using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly HashSet<string> _timingRuns = new(StringComparer.Ordinal);
    private int _timingQueued;
    private bool _timingRecovery;
    private int _timingLocalProduction;
    private readonly double _priorExemptSeconds;

    public double ExecutionElapsedSeconds => Math.Max(0, LiveElapsedSeconds -
        Math.Max(0, TimingMonitor.ExemptSeconds(TaskTiming.Build(Session).PhaseSeconds) - _priorExemptSeconds));

    private TimeSpan ExecutionRemaining
    {
        get
        {
            var limit = (Session.ExecutionBudget ?? _options.Budget).MaximumElapsed;
            return limit == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : limit - TimeSpan.FromSeconds(ExecutionElapsedSeconds);
        }
    }

    private double StageSecondsRemaining(string stage, CollaborationBudget budget)
    {
        if (stage.Length == 0) return double.PositiveInfinity;
        var duration = stage == "Planning" ? budget.MaximumPlanning : budget.MaximumReview;
        if (duration == Timeout.InfiniteTimeSpan) return double.PositiveInfinity;
        var limit = duration.TotalSeconds;
        lock (Session)
            return limit - Session.Dispatches.Where(call => TimingMonitor.BudgetPhase(call.Purpose) == stage).Sum(call => call.ActiveSeconds);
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

    private Task<ApprovalDecision> AwaitInvocationApprovalAsync(ApprovalRequest request, CancellationToken token, bool beforeDispatch = false) =>
        _approvals.RequestAsync(request, token, beforeDispatch ? ApprovalStage.Dispatch : ApprovalStage.Invocation);

    private async Task ObserveInactivityAsync(PeriodicTimer timer, string agent, string taskId, string runId,
        Func<long> lastActivity, Func<bool> running, CancellationToken token)
    {
        long reported = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (Session)
                    if (Session.Status != SessionStatus.Running || _approvals.PendingInvocation > 0) continue;
                var stamp = lastActivity();
                var quiet = System.Diagnostics.Stopwatch.GetElapsedTime(stamp);
                // A running command is shown with its own line and progress; the agent only waits for it.
                if (stamp == reported || quiet < TimeSpan.FromMinutes(2) || running()) continue;
                reported = stamp;
                Emit(new() { Kind = RuntimeEventKind.Status, Agent = agent, TaskId = taskId, RunId = runId,
                    Title = "Waiting for " + agent + " to answer", Detail = $"{agent} has sent nothing for {QuietSpan(quiet)}. The request is still open and goes on when it answers.",
                    NativeType = "provider_inactivity", Seconds = quiet.TotalSeconds });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>
    /// Stops a call that has gone completely silent. A render that never finishes or a command waiting on input shows up as
    /// no events at all; waiting forever costs hours and tokens. The caller turns the stop into a failed, fallback-eligible
    /// call so recovery continues from the files already on disk. The budget is read on every tick: a final delivery call that has started
    /// answering gets the delivery budget, and a call that never reported anything keeps the general stall limit.
    /// </summary>
    private async Task StopOnStallAsync(PeriodicTimer timer, string agent, string taskId, string runId,
        Func<long> lastActivity, Action<TimeSpan> stalled, Func<TimeSpan> budget, CancellationTokenSource stop, CancellationToken token)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                lock (Session)
                    if (Session.Status != SessionStatus.Running || _approvals.PendingInvocation > 0) continue;
                var quiet = System.Diagnostics.Stopwatch.GetElapsedTime(lastActivity());
                if (quiet < budget()) continue;
                Emit(new() { Kind = RuntimeEventKind.Status, Agent = agent, TaskId = taskId, RunId = runId, State = "Failed",
                    Title = "Stopped a stalled call", NativeType = "provider_stalled", Seconds = quiet.TotalSeconds,
                    Detail = $"{agent} reported nothing for {Format(quiet)}. T-Rex stopped the call; files already written are kept." });
                stalled(quiet);
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>The stall budget a call runs on: a final-delivery call gets the longer budget, everything else the general one.</summary>
    private TimeSpan StallBudget(string purpose, bool direct)
    {
        var limit = _options.StallLimit;
        if (limit == Timeout.InfiniteTimeSpan) return limit;
        var delivery = _options.DeliveryStallLimit;
        return IsFinalDelivery(purpose, direct) && delivery > limit ? delivery : limit;
    }

    /// <summary>
    /// The calls that deliver the request's own words to the user: the direct reply, the answer, and a repaired plan. A long synthesis
    /// is expected there, so they are not stopped on the general stall budget.
    /// </summary>
    internal static bool IsFinalDelivery(string purpose, bool direct) => direct || purpose is "the answer" or "plan repair";

    /// <summary>The step a stalled delivery message names.</summary>
    internal static string DeliveryStep(string purpose) => purpose.Length > 0 ? purpose : "the answer";

    /// <summary>
    /// The prompt a same-agent delivery retry receives: what the stopped call had already produced, and only the rest asked for. Nothing
    /// here authorizes a replay: the retry only happens for a call that showed no side effect, and it tells the agent not to run anything again.
    /// </summary>
    internal static string StallContinuation(string partial, string purpose) =>
        "\nSTALLED DELIVERY (the previous call was stopped after it went silent):\n"
        + (partial.Length > 0 ? "It had already produced this part of " + DeliveryStep(purpose) + ":\n" + partial + "\n" : "")
        + "Deliver only the rest of " + DeliveryStep(purpose) + ". Do not repeat what is above, do not start the work again, and do not re-run a command.\n";

    /// <summary>What a stalled final-delivery call had already produced, so the same agent can finish it instead of starting over.</summary>
    private sealed class StalledDelivery
    {
        /// <summary>The call reported text or tool activity before it went silent.</summary>
        public bool Reported { get; set; }
        /// <summary>The redacted text it had already produced.</summary>
        public string Partial { get; set; } = "";
    }

    /// <summary>
    /// A quiet span in words that read correctly: seconds under a minute and minutes above it, never "1 minutes", and the number is the
    /// span that was measured rather than a rounded minute.
    /// </summary>
    internal static string QuietSpan(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1))
        {
            var seconds = Math.Round(span.TotalSeconds);
            return $"{seconds:0} second{(seconds == 1 ? "" : "s")}";
        }
        var minutes = Math.Round(span.TotalMinutes, 1);
        return $"{minutes:0.#} minute{(minutes == 1 ? "" : "s")}";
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
        _ when _approvals.PendingInvocation > 0 && _approvals.PendingInvocation >= _timingRuns.Count => TaskTimingPhase.Waiting,
        _ when _approvals.PendingDispatch > 0 && _timingRuns.Count == 0 && _timingLocalProduction == 0 => TaskTimingPhase.Waiting,
        SessionStatus.Paused or SessionStatus.Stopping => TaskTimingPhase.Paused,
        _ when _timingRuns.Count > 0 || _timingLocalProduction > 0 => TaskTimingPhase.Active,
        _ when _timingRecovery => TaskTimingPhase.Recovery,
        _ when _timingQueued > 0 => TaskTimingPhase.Queue,
        _ => TaskTimingPhase.Orchestration,
    });
}
