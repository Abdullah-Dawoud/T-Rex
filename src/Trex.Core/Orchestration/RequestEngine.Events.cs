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
        Emit(new()
        {
            Kind = kind, Source = activity.Source, Agent = activity.ChildAgent.Length > 0 ? activity.ChildAgent : member.Name,
            Provider = member.Provider?.Name ?? member.Adapter.Provider, Model = member.Model ?? "Auto", TaskId = taskId, RunId = runId,
            ParentId = activity.ParentId.Length > 0 ? runId + "/" + activity.ParentId : runId,
            NativeId = activity.Id, NativeType = activity.NativeType, Title = activity.Kind == ActivityKind.Output ? "Command output" : activity.Text,
            Detail = activity.Kind == ActivityKind.Output ? activity.Text : activity.Detail, Path = activity.Path.Length > 0 ? activity.Path : activity.WorkingDirectory,
            Url = RecordedBrowserUrl(activity.Url),
            ExitCode = activity.ExitCode,
            Command = activity.Command.Length > 0 ? activity.Command : activity.Surface == AgentSurface.Terminal && activity.Kind == ActivityKind.ToolStarted ? activity.Text : "",
            WorkingDirectory = activity.WorkingDirectory,
            Stdout = activity.Stdout, Stderr = activity.Stderr, Seconds = activity.Seconds, State = activity.State,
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
    /// Moves work to the next agent of the configured team. Nothing is asked: the user's roster and roles already answered who may take over.
    /// Every switch is logged with the reason and both agent ids. It stops only when the user chose to stay with the selected agent,
    /// or when the bounded number of handoffs for the request is used.
    /// </summary>
    private Task<bool> ApproveFallbackAsync(TeamMember from, TeamMember to, string purpose, CancellationToken token, RecoveryOperation operation = RecoveryOperation.ReadOnly, string reason = "")
    {
        if (_options.Recovery.Mode == RecoveryMode.StaySelected) return Task.FromResult(false);
        var destination = RecoveryDestination.ForMember(to);
        reason = reason.Length > 0 ? reason : $"{from.Name} could not complete {purpose}";
        lock (_recoveryUses)
        {
            var used = _recoveryUses.GetValueOrDefault(destination);
            if (used >= _options.MaximumAutomaticHandoffs)
            {
                AddTimeline(TimelineKind.Warning, $"No handoff from {from.Id} to {to.Id}: the limit of {_options.MaximumAutomaticHandoffs} handoffs per destination is used. Reason: {reason}.");
                return Task.FromResult(false);
            }
            _recoveryUses[destination] = used + 1;
            _recoveryAuthorizations[to.Id] = (destination, true);
            AddTimeline(TimelineKind.Fallback, $"Handoff {from.Id} to {to.Id} ({used + 1} of {_options.MaximumAutomaticHandoffs}). Reason: {reason}. Destination: {FallbackDestination(to)}. Existing permissions remain in force.");
            _log?.Write("agent_handoff", new { session = Session.Id, from = from.Id, to = to.Id, reason, purpose, operation = operation.ToString() });
        }
        return Task.FromResult(true);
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
