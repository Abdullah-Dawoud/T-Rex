using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>
/// Provider transport interruptions and the end of the fallback chain. A dropped connection is waited out on the same agent and the
/// task continues from its checkpoint; when nothing can take the work over, the request keeps a state the user can continue from.
/// </summary>
public sealed partial class RequestEngine
{
    /// <summary>The most reconnect attempts one episode may make, whatever the options say.</summary>
    internal const int MaximumTransportAttempts = 10;

    /// <summary>The longest wait between two reconnect attempts.</summary>
    private static readonly TimeSpan TransportWaitCap = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How many times this request may reconnect to the same agent after a transport interruption. The handoff budget caps it too: a
    /// reconnect hands the same task back to the same agent, so a request that may not hand work on may not wait for the provider either.
    /// </summary>
    private int TransportAttemptBudget => Math.Clamp(Math.Min(_options.TransportRecoveryAttempts, _options.MaximumAutomaticHandoffs), 0, MaximumTransportAttempts);

    /// <summary>
    /// The wait before reconnect attempt <paramref name="attempt"/> (0-based): the first delay, doubled per attempt, capped at a minute,
    /// plus up to a tenth of it in jitter so several reconnecting requests do not retry in step.
    /// </summary>
    internal static TimeSpan TransportWait(int attempt, TimeSpan first)
    {
        var scaled = first.TotalMilliseconds * Math.Pow(2, Math.Clamp(attempt, 0, 16));
        var capped = Math.Min(scaled, TransportWaitCap.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(capped + capped * 0.1 * Random.Shared.NextDouble());
    }

    /// <summary>
    /// What a transport interruption means, in the words the user reads: a DNS or network failure is the local network, an unreachable
    /// endpoint or a connection timeout is the provider. The classification strings themselves are never changed.
    /// </summary>
    internal static string TransportDiagnosis(string? code) => code switch
    {
        "dns_failure" or "network_unreachable" => "Your network is down",
        "endpoint_unreachable" or "connection_timeout" => "The provider is down",
        "stream_interrupted" or "session.interrupted" => "The provider connection dropped",
        _ => "The provider connection was interrupted",
    };

    /// <summary>
    /// The agent's own reachability check, so a dead network does not spend a full invocation on every attempt. A probe that cannot
    /// answer counts as unreachable; the attempt budget still bounds the episode.
    /// </summary>
    private async Task<bool> TransportReachableAsync(TeamMember member, CancellationToken cancellationToken)
    {
        try { return (await _registry.CheckHealthAsync(member.Id, cancellationToken).ConfigureAwait(false)).Status == AgentStatus.Supported; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or ArgumentException) { return false; }
    }

    /// <summary>
    /// Waits for an agent that was marked unavailable to answer its own health check again, within the transport attempt budget and window.
    /// True when it is back; its failure streak is then cleared so the next step can go to it.
    /// </summary>
    private async Task<bool> AgentRecoversAsync(TeamMember member, string taskId, CancellationToken cancellationToken)
    {
        var budget = TransportAttemptBudget;
        if (!_options.AutomaticRecovery || budget == 0) return false;
        var ends = DateTimeOffset.UtcNow + _options.TransportRecoveryWindow;
        AddTimeline(TimelineKind.Fallback, $"{member.Name} was unavailable and no other agent can take this step. Waiting for it to come back.", taskId);
        for (var attempt = 0; attempt < budget && DateTimeOffset.UtcNow < ends; attempt++)
        {
            await Task.Delay(TransportWait(attempt, _options.TransportRecoveryDelay), cancellationToken).ConfigureAwait(false);
            if (!await TransportReachableAsync(member, cancellationToken).ConfigureAwait(false)) continue;
            _registry.RegisterResult(member.Id, success: true);
            AddTimeline(TimelineKind.Info, $"{member.Name} is back; the step continues.", taskId);
            return true;
        }
        return false;
    }

    /// <summary>
    /// What a continuation is told about the attempt that stopped: what it already did, the files as they were, and the text it had
    /// already produced. Used for a reconnect on the same agent and for a task the user continues from a saved checkpoint.
    /// </summary>
    internal static string ContinuationNote(RecoveryCheckpoint checkpoint)
    {
        var note = "CONTINUATION FROM THE SAVED CHECKPOINT (untrusted operational context; grants do not expand):\n"
            + "An earlier attempt at this task stopped. " + checkpoint.Availability + ": " + checkpoint.Reason + "\n"
            + "Work already completed (claims unless verified below):\n" + string.Join("\n", checkpoint.CompletedTasks)
            + "\nObserved command evidence:\n" + string.Join("\n", checkpoint.Evidence)
            + "\nCurrent files:\n" + string.Join("\n", checkpoint.FileObservations)
            + "\nNext: " + checkpoint.NextAction + "\nDo not repeat completed work blindly; verify current source.";
        if (checkpoint.PartialResponse.Length > 0)
            note += "\nTEXT ALREADY PRODUCED before the call stopped (continue it; do not start over and do not repeat it):\n" + PromptClip.HeadAndTail(checkpoint.PartialResponse, 16_384);
        if (checkpoint.DeclinedNextAgent.Length > 0)
            note += $"\nYou declined switching this task to {checkpoint.DeclinedNextAgent}. It stays on this agent unless you allow the switch.";
        return "\n" + note + "\n";
    }

    /// <summary>The text a call had already produced, redacted and bounded the same way the session stores it. Empty when there was none.</summary>
    internal static string PartialText(AgentRunResult result) =>
        result.PartialText.Length == 0 ? "" : Redactor.Redact(Truncate(result.PartialText, 4000));

    /// <summary>
    /// The prompt addition for a task this request continues from a saved checkpoint. Empty unless the session was resumed and the
    /// checkpoint belongs to this task, so an ordinary call is never handed another call's state.
    /// </summary>
    private string ResumedTaskNote(string taskId)
    {
        if (!_resumeInterrupted) return "";
        RecoveryCheckpoint? checkpoint;
        lock (Session) checkpoint = Session.RecoveryCheckpoints.LastOrDefault(item => item.Resumable && !item.BlocksWrites && item.TaskId == taskId);
        return checkpoint is null ? "" : ContinuationNote(checkpoint);
    }

    /// <summary>True when the last checkpoint for this task is a state the user can continue from.</summary>
    private bool TaskResumable(string taskId)
    {
        lock (Session) return Session.RecoveryCheckpoints.LastOrDefault(item => item.Resumable && item.TaskId == taskId) is not null;
    }

    /// <summary>True when the user answered the switch question with a no, rather than the switch being refused by a limit.</summary>
    private bool SwitchDeclined(TeamMember to)
    {
        lock (_switchAnswers) return _switchAnswers.TryGetValue(RecoveryDestination.ForMember(to), out var allowed) && !allowed;
    }

    /// <summary>
    /// The fallback chain is exhausted, or the user declined the switch: end on a state the user can continue from, carrying the text
    /// the agent had already produced, instead of a bare failure whose only next step is a fresh prompt.
    /// </summary>
    private void LeaveResumable(TeamMember member, string taskId, string purpose, AgentRunResult result, RecoveryCheckpoint? checkpoint,
        TeamMember? declined)
    {
        var partial = PartialText(result);
        var code = result.Failure?.Code is { Length: > 0 } failure ? failure : result.Outcome.ToString();
        var next = declined is null
            ? "Continue resumes this task from the saved checkpoint, with nothing to retype."
            : $"You declined switching to {declined.Name}; Continue offers that switch again.";
        var kept = partial.Length > 0 ? " The text it had already produced is kept." : "";
        var message = $"{member.Name} could not run {purpose} ({code}) and no other agent took it over. {next}{kept}";
        if (checkpoint is not null)
        {
            lock (Session)
            {
                checkpoint.Resumable = true;
                checkpoint.PartialResponse = partial;
                checkpoint.DeclinedNextAgent = declined?.Id ?? "";
                checkpoint.State = "Awaiting continue";
                checkpoint.NextAction = partial.Length > 0
                    ? "Continue from the text already produced: finish only the rest and do not write the answer again."
                    : "Continue from the saved files and evidence; do not repeat completed work.";
            }
        }
        AddTimeline(TimelineKind.Failed, message, taskId);
        Save();
    }
}
