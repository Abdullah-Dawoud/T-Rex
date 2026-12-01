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

    private async Task<bool> ApproveFallbackAsync(TeamMember from, TeamMember to, string purpose, CancellationToken token, RecoveryOperation operation = RecoveryOperation.ReadOnly)
    {
        if (_options.Recovery.Mode == RecoveryMode.StaySelected) return false;
        var destination = RecoveryDestination.ForMember(to);
        lock (_recoveryUses)
        {
            var used = _recoveryUses.GetValueOrDefault(destination);
            // The user's own roster is their consent: with Auto failover on, an enabled agent takes over without a prompt.
            // Moving work from a local model to a cloud destination still asks, because the data would leave this computer.
            var leavesComputer = RecoveryDestination.ForMember(from).Privacy == Agents.PrivacyKind.Local && destination.Privacy != Agents.PrivacyKind.Local;
            // Full Access and Automatic routing are the user's standing consent to use their enabled agents: a Leader, Backup Leader,
            // worker or Backup Worker takes over without a prompt, whatever the destination. Only the handoff limit still stops it.
            var autonomous = FullAccessGranted || (_options.AutoFailover && _options.Routing == Trex.Core.Settings.RoutingPreset.Automatic);
            var onRoster = _options.Members.Any(member => member.Id.Equals(to.Id, StringComparison.OrdinalIgnoreCase));
            if (autonomous && onRoster && used >= _options.MaximumAutomaticHandoffs) return false;
            if (_options.AutomaticRecovery && (_options.AutoFailover || autonomous) && (autonomous || !leavesComputer) && used < _options.MaximumAutomaticHandoffs
                && onRoster)
            {
                _recoveryUses[destination] = used + 1;
                _recoveryAuthorizations[to.Id] = (destination, true);
                AddTimeline(TimelineKind.Fallback, $"Automatic handoff to {to.Name} / {to.Model ?? "Auto"} ({used + 1} of {_options.MaximumAutomaticHandoffs}) after {from.Name} could not complete {purpose}. Destination: {FallbackDestination(to)}. Existing permissions remain in force.");
                return true;
            }
            if (_options.AutomaticRecovery && _options.Recovery.CanAutoSwitch(destination, operation, used, _options.Projectless ? "" : _options.Project))
            {
                _recoveryUses[destination] = used + 1;
                _recoveryAuthorizations[to.Id] = (destination, true);
                AddTimeline(TimelineKind.Fallback, $"Preapproved continuation: {to.Name} / {to.Model ?? "Auto"}; bounded invocation {used + 1}. Destination: {FallbackDestination(to)}. Existing permissions remain in force.");
                return true;
            }
        }
        SetStatus(SessionStatus.WaitingForApproval);
        AddTimeline(TimelineKind.Approval, $"Alternative available: {to.Name}. Waiting for permission to change agent for {purpose}.");
        try
        {
            var decision = await _approvals.RequestAsync(new("Use another agent?", $"{from.Name} cannot complete {purpose}.\nAlternative: {to.Name} / {to.Model ?? "Auto"}\nDestination: {FallbackDestination(to)}\nPrivacy: {to.Privacy}\nOperation: {operation}. Cost and native capabilities may differ. Usage and pricing are not guaranteed. Existing project/tool permissions still apply.", [to.Name]), token, ApprovalStage.Request).ConfigureAwait(false);
            var allowed = ApprovalCoordinator.Allows(decision);
            if (allowed) lock (_recoveryUses) _recoveryAuthorizations[to.Id] = (destination, false);
            return allowed;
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
