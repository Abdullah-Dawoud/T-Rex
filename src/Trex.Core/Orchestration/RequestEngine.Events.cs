using Trex.Core.Agents;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    public event Action<RuntimeEvent>? RuntimeEventAdded;
    private void Emit(RuntimeEvent item)
    {
        ObserveTiming(item);
        var recorded = RuntimeEvents.Append(Session, item);
        RuntimeEventAdded?.Invoke(recorded);
    }

    private void ObserveRuntimeActivity(TeamMember member, string taskId, string runId, AgentActivity activity)
    {
        var kind = activity.EventKind ?? (activity.Surface == AgentSurface.Terminal ? activity.Kind switch
        {
            ActivityKind.ToolStarted => RuntimeEventKind.CommandStarted, ActivityKind.ToolFinished => RuntimeEventKind.CommandCompleted,
            ActivityKind.Output => RuntimeEventKind.CommandOutput, _ => RuntimeEventKind.Status,
        } : activity.Kind switch
        {
            ActivityKind.ToolStarted => RuntimeEventKind.ToolStarted, ActivityKind.ToolFinished => RuntimeEventKind.ToolCompleted,
            _ => RuntimeEventKind.Status,
        });
        // Provider output arrives with its terminal colour and cursor sequences. They are stripped here, at the one funnel where
        // an agent's own output becomes an event, so no screen has to render an escape byte.
        var text = Trex.Core.Runtime.Redactor.StripAnsi(activity.Text);
        var detail = Trex.Core.Runtime.Redactor.StripAnsi(activity.Detail);
        // A line that was nothing but a sequence carries no words once the sequence is gone; an empty row is noise.
        if (activity.Kind == ActivityKind.Output && text.Trim().Length == 0 && detail.Trim().Length == 0) return;
        Emit(new()
        {
            Kind = kind, Source = activity.Source, Agent = activity.ChildAgent.Length > 0 ? activity.ChildAgent : member.Name,
            Provider = member.Provider?.Name ?? member.Adapter.Provider, Model = member.Model ?? "Auto", TaskId = taskId, RunId = runId,
            ParentId = activity.ParentId.Length > 0 ? runId + "/" + activity.ParentId : runId,
            NativeId = activity.Id, NativeType = activity.NativeType, Title = activity.Kind == ActivityKind.Output ? "Command output" : text,
            Detail = activity.Kind == ActivityKind.Output ? text : detail, Path = activity.Path.Length > 0 ? activity.Path : activity.WorkingDirectory,
            Url = RecordedBrowserUrl(activity.Url),
            ExitCode = activity.ExitCode,
            Command = activity.Command.Length > 0 ? activity.Command : activity.Surface == AgentSurface.Terminal && activity.Kind == ActivityKind.ToolStarted ? activity.Text : "",
            WorkingDirectory = activity.WorkingDirectory, Purpose = activity.Purpose,
            Stdout = activity.Stdout is null ? null : Trex.Core.Runtime.Redactor.StripAnsi(activity.Stdout),
            Stderr = activity.Stderr is null ? null : Trex.Core.Runtime.Redactor.StripAnsi(activity.Stderr), Seconds = activity.Seconds, State = activity.State,
            Usage = activity.Usage,
        });
    }

    private static string RecordedBrowserUrl(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.UserInfo.Length > 0 || !Trex.Core.Runtime.PreviewPolicy.IsAllowedWebTab(uri)) return "";
        var value = (uri.IsLoopback ? new UriBuilder(uri) { Query = "", Fragment = "" }.Uri : uri).AbsoluteUri;
        return Trex.Core.Runtime.Redactor.Redact(value) == value ? value : "";
    }

    private static RuntimeEventKind TimelineEvent(TimelineKind kind) => kind switch
    {
        TimelineKind.Start => RuntimeEventKind.Status, TimelineKind.Failed => RuntimeEventKind.Error,
        TimelineKind.Fallback => RuntimeEventKind.Retry, TimelineKind.Approval => RuntimeEventKind.ApprovalRequired,
        _ => RuntimeEventKind.Status,
    };

    /// <summary>
    /// Moves work to another agent of the configured team, as the user's recovery mode says: StaySelected never switches,
    /// Preapproved switches without asking, and AskBeforeSwitching asks once per destination in the request before the first switch
    /// to it. With automatic failover turned off, no switch is automatic: every path that would move work asks, whatever the mode
    /// (StaySelected still never switches). Every switch is logged with the reason and both agent ids, and the bounded number of
    /// handoffs per destination applies in every mode.
    /// </summary>
    /// <param name="userChose">The user already picked this agent for the work (they enabled it when T-Rex proposed it), so nothing more is asked.</param>
    private async Task<bool> ApproveFallbackAsync(TeamMember from, TeamMember to, string purpose, CancellationToken token, RecoveryOperation operation = RecoveryOperation.ReadOnly, string reason = "",
        bool userChose = false)
    {
        if (_options.Recovery.Mode == RecoveryMode.StaySelected) return false;
        var destination = RecoveryDestination.ForMember(to);
        reason = reason.Length > 0 ? reason : $"{from.Name} could not complete {purpose}";
        bool LimitUsed()
        {
            lock (_recoveryUses)
            {
                if (_recoveryUses.GetValueOrDefault(destination) < _options.MaximumAutomaticHandoffs) return false;
                AddTimeline(TimelineKind.Warning, $"No handoff from {from.Id} to {to.Id}: the limit of {_options.MaximumAutomaticHandoffs} handoffs per destination is used. Reason: {reason}.");
                return true;
            }
        }
        if (LimitUsed()) return false;
        var ask = _options.Recovery.Mode == RecoveryMode.AskBeforeSwitching || _options.MaxAutoFallbacks <= 0;
        if (ask && !userChose && !await AskToSwitchAsync(from, to, purpose, destination, reason, token).ConfigureAwait(false))
            return false;
        lock (_recoveryUses)
        {
            var used = _recoveryUses.GetValueOrDefault(destination);
            if (used >= _options.MaximumAutomaticHandoffs)
            {
                AddTimeline(TimelineKind.Warning, $"No handoff from {from.Id} to {to.Id}: the limit of {_options.MaximumAutomaticHandoffs} handoffs per destination is used. Reason: {reason}.");
                return false;
            }
            _recoveryUses[destination] = used + 1;
            _recoveryAuthorizations[to.Id] = (destination, true);
            AddTimeline(TimelineKind.Fallback, $"Handoff {from.Id} to {to.Id} ({used + 1} of {_options.MaximumAutomaticHandoffs}). Reason: {reason}. Destination: {FallbackDestination(to)}. Existing permissions remain in force.");
            _log?.Write("agent_handoff", new { session = Session.Id, from = from.Id, to = to.Id, reason, purpose, operation = operation.ToString() });
        }
        return true;
    }

    /// <summary>Destinations the user already allowed a switch to in this request, and those the user refused.</summary>
    private readonly Dictionary<RecoveryDestination, bool> _switchAnswers = [];
    private readonly SemaphoreSlim _switchQuestion = new(1, 1);

    /// <summary>
    /// The AskBeforeSwitching question: may work move from one agent to another? Asked once per destination in a request; the answer
    /// is reused for later switches to the same destination. Concurrent switches wait for the one question.
    /// </summary>
    private async Task<bool> AskToSwitchAsync(TeamMember from, TeamMember to, string purpose, RecoveryDestination destination, string reason, CancellationToken token)
    {
        await _switchQuestion.WaitAsync(token).ConfigureAwait(false);
        try
        {
            lock (_switchAnswers) if (_switchAnswers.TryGetValue(destination, out var known)) return known;
            SetStatus(SessionStatus.WaitingForApproval);
            AddTimeline(TimelineKind.Approval, $"{reason}. Asking before switching {purpose} to {to.Name}.");
            ApprovalDecision decision;
            try
            {
                decision = await _approvals.RequestAsync(new("Switch to another agent?",
                    $"{reason}.\nT-Rex can hand {purpose} to {to.Name} / {to.Model ?? "Auto"}.\nDestination: {FallbackDestination(to)}\nPrivacy: {to.Privacy}\nYour recovery setting is \"Ask before switching\".",
                    [to.Name]) { Risk = ApprovalRisk.ExternalWrite, Target = to.Id }, token, ApprovalStage.Request).ConfigureAwait(false);
            }
            finally { SetStatus(SessionStatus.Running); }
            var allowed = ApprovalCoordinator.Allows(decision);
            lock (_switchAnswers) _switchAnswers[destination] = allowed;
            if (!allowed) AddTimeline(TimelineKind.Warning, $"Switch from {from.Id} to {to.Id} declined. {from.Name} keeps {purpose}.");
            return allowed;
        }
        finally { _switchQuestion.Release(); }
    }

    /// <summary>
    /// The only handoff question that remains: no agent on the configured team can take the work. T-Rex proposes the smallest fix,
    /// enabling one more agent that is already set up, and asks once. A yes adds the agent for this request only.
    /// </summary>
    private async Task<TeamMember?> ProposeSpareAgentAsync(TeamMember failed, string purpose, bool needsWrite, bool requireCommands, string why, CancellationToken token)
    {
        if (_options.Recovery.Mode == RecoveryMode.StaySelected) return null;
        var spare = _options.SpareMembers.FirstOrDefault(member => member.Id != failed.Id && _enabledSpares.All(added => added.Id != member.Id)
            && _registry.Health(member.Id).Healthy && ConfigurationFailure(member) is null && !ConsumptionExhausted(member)
            && (!needsWrite || member.CanWrite) && (!requireCommands || member.Adapter.Capabilities.Contains(Capability.RunCommands)));
        if (spare is null) return null;
        SetStatus(SessionStatus.WaitingForApproval);
        AddTimeline(TimelineKind.Approval, $"No agent on your team can take {purpose}. Proposed fix: enable {spare.Name} for this request.");
        try
        {
            var decision = await _approvals.RequestAsync(new("Enable one more agent?",
                $"No agent on your team can take '{purpose}' ({why}).\nSmallest fix: enable {spare.Name} / {spare.Model ?? "Auto"} for this request.\nDestination: {FallbackDestination(spare)}\nPrivacy: {spare.Privacy}",
                [spare.Name]) { Risk = ApprovalRisk.ExternalWrite, Target = spare.Id }, token, ApprovalStage.Request).ConfigureAwait(false);
            if (!ApprovalCoordinator.Allows(decision)) return null;
            lock (_enabledSpares) _enabledSpares.Add(spare);
            return spare;
        }
        finally { SetStatus(SessionStatus.Running); }
    }

    internal static string FallbackDestination(TeamMember member)
    {
        if (member.Provider is not { } provider) return member.Adapter.DataDestination(member.Model);
        var endpoint = Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri)
            ? new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Path) : "Endpoint unavailable";
        return Trex.Core.Runtime.Redactor.Redact(provider.Name + " / " + endpoint);
    }
}
