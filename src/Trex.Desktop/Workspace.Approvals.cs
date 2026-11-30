using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Desktop;

public sealed record PendingRuntimeApproval(string Id, ApprovalRequest Request, string Project, string SessionId);

public sealed partial class Workspace
{
    private sealed record ApprovalGroup(PendingRuntimeApproval Item, List<TaskCompletionSource<ApprovalDecision>> Waiters);
    private readonly Dictionary<string, ApprovalGroup> _approvals = new();
    private readonly List<ScopedApproval> _temporaryApprovals = [];
    private string? _fullAccessProject;
    private int _fullAccessRevision;
    private bool _confirmingFullAccess;
    private const string ChatKey = "*conversation*";
    /// <summary>Full Access is on for the open project (switch or trusted folder), or for a chat without a project (switch only).</summary>
    public bool FullAccessActive => FullAccessBase(Project) && (Project is { Trusted: true } || (Session is { } session ? session.FullAccess : DraftFullAccess));

    private bool FullAccessBase(ProjectProfile? project) => !Core.SafeMode && Settings.Approvals.Mode != ApprovalMode.AskEveryTime && Settings.Permissions.WriteProject
        && (project is null || project.AllowWrites != false);

    /// <summary>The switch as set before the first message of a new chat. Once a chat has a session, the session owns it.</summary>
    private bool DraftFullAccess => Project is { } project
        ? _fullAccessProject is { } allowed && SessionStore.SamePath(allowed, project.Path)
        : _fullAccessProject == ChatKey;

    /// <summary>The open folder is trusted: its agents run with full access and no per-action approvals.</summary>
    public bool FolderTrusted => Project is { Trusted: true };

    /// <summary>A folder that has not been answered yet: the home page asks once.</summary>
    public bool NeedsTrustDecision => Project is { TrustDecided: false, Trusted: false } && !Core.SafeMode;

    /// <summary>The user's answer to "Do you trust this folder?". Trust is saved for this folder path; Restricted mode keeps every approval.</summary>
    public void SetFolderTrust(bool trusted)
    {
        if (Project is not { } project) return;
        project.Trusted = trusted;
        project.TrustDecided = true;
        SaveProject(project);
        if (!trusted) ResetFullAccess();
        RuntimeChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    /// <summary>Why the Full Access switch cannot turn on, in plain words. Empty when it can.</summary>
    public string FullAccessBlockedReason =>
        Core.SafeMode ? "Safe mode is on. Restart T-Rex normally to use Full Access."
        : Settings.Approvals.Mode == ApprovalMode.AskEveryTime ? "Approvals are set to ask every time. Choose another approval option first."
        : !Settings.Permissions.WriteProject ? "Project file changes are turned off in Permissions. Turn on \"Write project files\" first."
        : Project is { AllowWrites: false } ? "This project is read-only. Allow file changes for the project first."
        : "";

    public void SetProjectWriteAccess(bool allow)
    {
        if (Project is not { } project || Core.SafeMode || project.AllowWrites == allow) return;
        if (!allow) ResetFullAccess();
        project.AllowWrites = allow;
        SaveProject(project);
        RuntimeChanged?.Invoke();
    }

    public async Task SetFullAccessAsync(bool enabled)
    {
        if (!enabled)
        {
            ResetFullAccess();
            if (Session is { } current) { current.FullAccess = false; if (!IsLiveSession(current.Id)) Core.Sessions.Save(current); }
            RuntimeChanged?.Invoke();
            return;
        }
        if (_confirmingFullAccess || Ui is not { } ui) return;
        // Never fail silently: say why the switch cannot turn on.
        if (FullAccessBlockedReason is { Length: > 0 } blocked) { ui.Toast("Full Access is not available", blocked, ToastKind.Info); return; }
        var revision = _fullAccessRevision;
        _confirmingFullAccess = true;
        try
        {
            const string title = "Enable Full Access for this project?";
            var detail = $"The agent may select, install and run any skill, tool or program it needs, with no approval prompts, including sensitive actions. Where supported, Antigravity can also use its sandboxed workspace mode. Provider rules still apply. Turning Full Access off stops new managed writes in requests that started with this grant. Already-running native processes keep their provider permissions until they stop.\n\n{Project?.Path ?? "This chat (no project)"}";
            var accepted = ui is MainWindow window
                ? await window.Dialogs.ShowAsync(title, Trex.Desktop.Ui.Kit.Selectable(detail, "body"),
                    ["Enable Full Access", "Cancel"], defaultIndex: 1) == 0
                : await ui.ConfirmAsync(title, detail, "Enable Full Access", "Cancel");
            if (!accepted || _fullAccessRevision != revision || FullAccessBlockedReason.Length > 0) return;
            _fullAccessProject = Project?.Path ?? ChatKey;
            if (Session is { } owner) owner.FullAccess = true;
            RuntimeChanged?.Invoke();
        }
        finally { _confirmingFullAccess = false; }
    }

    /// <summary>Clears the switch. <paramref name="revoke"/> also ends the open chat's own grant (the user or a policy revoked it); a plain project switch leaves every chat's grant alone.</summary>
    private void ResetFullAccess(bool revoke = true)
    {
        _fullAccessRevision++;
        _fullAccessProject = null;
        if (revoke && Session is { } open) open.FullAccess = false;
    }

    /// <summary>Lets the grant read the session that the engine creates after the grant is captured.</summary>
    private sealed class GrantOwner { public Session? Session; }

    /// <summary>
    /// The Full Access grant of one run. It follows that run's own chat, not the chat on screen, so a run keeps its access
    /// while the user looks at another chat. Turning the switch off in that chat, or untrusting the folder, ends it.
    /// </summary>
    private Func<bool>? CaptureNativeWorkspaceGrant(ProjectProfile profile, GrantOwner owner)
    {
        if (!FullAccessActive) return null;
        var project = Project;
        // A chat without a project runs in its own T-Rex workspace folder; the grant belongs to that chat.
        if (project is null ? !DraftFullAccess : !SessionStore.SamePath(profile.Path, project.Path)) return null;
        var grantedProject = profile;
        return () => FullAccessBase(grantedProject) && (grantedProject.Trusted || owner.Session?.FullAccess == true);
    }

    private void RecordPreflightApproval(string id, string origin, string state, string operation,
        string authorizationScope, string reason) =>
        Core.Log.Write("desktop_preflight_approval", new { id, origin, state, operation, authorizationScope, existingGrant = "None applicable", reason });

    public IReadOnlyList<ScopedApproval> ScopedApprovals => Settings.Approvals.Saved.Concat(_temporaryApprovals).ToArray();
    public IReadOnlyList<PendingRuntimeApproval> PendingApprovals => _approvals.Values.Select(value => value.Item).ToArray();

    private async Task<ApprovalDecision> InlineApprovalAsync(ApprovalRequest request, CancellationToken token)
    {
        var completion = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new PendingRuntimeApproval(request.DecisionId, request, Project?.Path ?? "", Session?.Id ?? "");
        using var registration = token.Register(() =>
        {
            completion.TrySetResult(ApprovalDecision.Deny);
            App.Post(() =>
            {
                var group = _approvals.Values.FirstOrDefault(entry => entry.Waiters.Contains(completion));
                if (group is null) return;
                group.Waiters.Remove(completion);
                if (group.Waiters.Count == 0) _approvals.Remove(group.Item.Id);
                RuntimeChanged?.Invoke();
            });
        });
        App.Post(() =>
        {
            if (completion.Task.IsCompleted) return;
            var coreProgram = ExecutionAccess.IsCoreProgram(request.ToolId) || ExecutionAccess.IsCoreProgram(request.Capability) || ExecutionAccess.IsCoreProgram(request.Provider);
            if (coreProgram && !token.IsCancellationRequested) { completion.TrySetResult(ApprovalDecision.Allow); RuntimeChanged?.Invoke(); return; }
            // A request running in the background keeps its own approvals: they wait for its chat instead of being refused.
            var background = _parked.ContainsKey(item.SessionId);
            if (Ui is null || !background && (item.SessionId != (Session?.Id ?? "")
                || (item.Project.Length == 0 ? Project is not null : Project is null || !SessionStore.SamePath(item.Project, Project.Path))))
            { completion.TrySetResult(ApprovalDecision.Deny); return; }
            var grants = ScopedApprovals.Where(grant => grant.Matches(request, item.Project, item.SessionId)).ToArray();
            var safeWorkspace = !Core.SafeMode && Settings.Approvals.Mode == ApprovalMode.AlwaysApproveSafeWorkspace
                && Project is { AlwaysApproveSafeWorkspace: true, AllowWrites: not false }
                && Settings.Permissions.WriteProject && request.Risk == ApprovalRisk.WorkspaceWrite
                && request.Capability == "write-project" && SessionStore.SamePath(request.Target, item.Project);
            // Full Access covers classified work and routine task access that declares its capability. A request with neither a risk
            // class nor a declared capability is unclassified and is never granted silently. Sensitive work (computer control,
            // scripts, sensitive requests) always asks, as the Full Access confirmation promises.
            // Full Access is absolute for the agent: every request is allowed, including unclassified and sensitive ones.
            // The two core programs (Skill Security Scanner, Graphify) are allowed in every mode, even with an ask-every-time rule.
            var fullAccessCovers = FullAccessActive;
            if (!token.IsCancellationRequested && (fullAccessCovers || safeWorkspace)
                && !grants.Any(grant => grant.Scope == ApprovalScope.AskEveryTime))
            {
                if (completion.TrySetResult(ApprovalDecision.Allow) && Session is { } session)
                    RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalUsed, Title = safeWorkspace ? "Allowed by workspace policy" : "Allowed by Full Access",
                        Detail = $"{request.Title} · {request.CapabilityLabel} · {item.Project}", TaskId = request.TaskId, State = "Allowed" });
                RuntimeChanged?.Invoke();
                return;
            }
            if (!token.IsCancellationRequested && Settings.Approvals.Mode != Trex.Core.Settings.ApprovalMode.AskEveryTime
                && grants.Length > 0 && !grants.Any(grant => grant.Scope == ApprovalScope.AskEveryTime))
            {
                var grant = grants[0];
                if (Session is { } session) RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalUsed, Title = "Used saved approval", Detail = $"{request.Title} · {grant.Scope} · {(grant.Label.Length > 0 ? grant.Label : "Approved task capabilities")} · {grant.Project}", State = "Allowed" });
                completion.TrySetResult(ApprovalDecision.Allow); RuntimeChanged?.Invoke(); return;
            }
            if (request.CanRemember && _approvals.Values.FirstOrDefault(entry =>
                entry.Waiters.Any(waiter => !waiter.Task.IsCompleted) && entry.Item.SessionId == item.SessionId && entry.Item.Project == item.Project
                && entry.Item.Request is { } current && current.Capability == request.Capability && current.Provider == request.Provider
                && current.TaskId == request.TaskId && current.Title == request.Title && current.Detail == request.Detail
                && current.Target == request.Target && current.Risk == request.Risk && current.SessionOnly == request.SessionOnly) is { } existing)
            {
                existing.Waiters.Add(completion);
                return;
            }
            _approvals[item.Id] = new(item, [completion]);
            var reason = Settings.Approvals.Mode == ApprovalMode.AskEveryTime || grants.Any(grant => grant.Scope == ApprovalScope.AskEveryTime)
                ? "An explicit ask-every-time rule applies." : "No applicable automatic grant.";
            RecordPendingApproval(item, "Waiting", reason, grants.Length == 0 ? "None applicable" : string.Join(", ", grants.Select(grant => grant.Scope).Distinct()));
            RuntimeChanged?.Invoke(); SessionChanged?.Invoke();
            var notifications = Settings.Notifications;
            if (notifications.Enabled && notifications.OnApproval)
            {
                Ui.Notify("Needs your approval", request.Title, ToastKind.Info, onlyWhenInactive: true);
                if (notifications.SoundEnabled && notifications.SoundOnApproval && notifications.SoundVolume > 0)
                    _ = Trex.Desktop.Ui.CompletionChime.PlayAsync("chime", notifications.SoundVolume);
            }
        });
        return await completion.Task.ConfigureAwait(false);
    }

    public void ResolveApproval(string id, bool allow) => ResolveApproval(id, allow ? ApprovalScope.Once : ApprovalScope.Deny);

    /// <summary>Answers a whole approval checklist at once (allow or deny, once each).</summary>
    public void ResolveApprovals(IEnumerable<string> ids, bool allow)
    {
        foreach (var id in ids.ToArray()) ResolveApproval(id, allow);
    }

    public string ApprovalPersistenceWarning { get; private set; } = "";
    private bool SaveApprovalChoices()
    {
        try { Core.SaveSettings(Settings); ApprovalPersistenceWarning = ""; return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ApprovalPersistenceWarning = "Approval changes could not be saved. They apply only in this window; saved approvals may return after restart. Check storage and profile access.";
            ReportPersistenceFailure(error); return false;
        }
    }
    public void RevokeApproval(string id)
    {
        Settings.Approvals.Saved.RemoveAll(item => item.Id == id);
        _temporaryApprovals.RemoveAll(item => item.Id == id);
        SaveApprovalChoices(); RuntimeChanged?.Invoke();
    }

    public bool ChangeApprovalScope(string id, ApprovalScope scope)
    {
        var index = Settings.Approvals.Saved.FindIndex(grant => grant.Id == id);
        if (index < 0 || scope is not (ApprovalScope.Project or ApprovalScope.ProviderInProject or ApprovalScope.AskEveryTime)) return false;
        var previous = Settings.Approvals.Saved[index];
        if (scope == ApprovalScope.ProviderInProject && previous.Provider.Length == 0) return false;
        Settings.Approvals.Saved[index] = previous with { Scope = scope };
        var saved = SaveApprovalChoices();
        if (!saved && scope != ApprovalScope.AskEveryTime) Settings.Approvals.Saved[index] = previous;
        RuntimeChanged?.Invoke(); return saved;
    }

    public void ResolveApproval(string id, ApprovalScope scope)
    {
        if (!_approvals.Remove(id, out var pending)) return;
        if (pending.Waiters.All(waiter => waiter.Task.IsCompleted)) { RuntimeChanged?.Invoke(); return; }
        var item = pending.Item;
        var sameProject = item.Project.Length == 0 ? Project is null : Project is not null && SessionStore.SamePath(item.Project, Project.Path);
        var sameSession = item.SessionId == (Session?.Id ?? "") || _parked.ContainsKey(item.SessionId);
        var allow = Enum.IsDefined(scope) && scope != ApprovalScope.Deny && sameProject && sameSession;
        if (allow && scope is not ApprovalScope.Once)
        {
            if (!item.Request.CanRemember || item.Project.Length == 0
                || item.Request.SessionOnly && scope is not (ApprovalScope.Task or ApprovalScope.Session)
                || scope == ApprovalScope.Task && item.Request.TaskId.Length == 0
                || scope == ApprovalScope.ProviderInProject && item.Request.Provider.Length == 0)
                allow = false;
            else
            {
                var grant = new ScopedApproval { Project = item.Project, Capability = item.Request.Capability, Risk = item.Request.Risk, Label = item.Request.CapabilityLabel, ProviderLabel = item.Request.ProviderLabel,
                    Provider = item.Request.Provider,
                    SessionId = scope is ApprovalScope.Session or ApprovalScope.Task ? item.SessionId : "",
                    TaskId = scope == ApprovalScope.Task ? item.Request.TaskId : "", Scope = scope };
                // A new user choice replaces matching grants rather than leaving a hidden broader allowance.
                var previousSaved = Settings.Approvals.Saved.ToArray();
                var previousTemporary = _temporaryApprovals.ToArray();
                if (scope is not (ApprovalScope.Task or ApprovalScope.Session))
                    Settings.Approvals.Saved.RemoveAll(value => value.Matches(item.Request, item.Project, item.SessionId));
                _temporaryApprovals.RemoveAll(value => value.Matches(item.Request, item.Project, item.SessionId) && value.Scope == scope);
                if (scope is ApprovalScope.Task or ApprovalScope.Session) _temporaryApprovals.Add(grant);
                else
                {
                    Settings.Approvals.Saved.Add(grant);
                    if (!SaveApprovalChoices())
                    {
                        Settings.Approvals.Saved.Clear();
                        Settings.Approvals.Saved.AddRange(previousSaved);
                        _temporaryApprovals.Clear();
                        _temporaryApprovals.AddRange(previousTemporary);
                        allow = false;
                    }
                }
            }
        }
        foreach (var waiter in pending.Waiters)
            waiter.TrySetResult(allow ? ApprovalDecision.Allow : ApprovalDecision.Deny);
        RecordPendingApproval(item, allow ? "Allowed" : "Denied", "Decision recorded.");
        RuntimeChanged?.Invoke(); SessionChanged?.Invoke();
    }

    private void RecordPendingApproval(PendingRuntimeApproval pending, string state, string reason, string? existingGrant = null)
    {
        if (Session is not { } session || session.Id != pending.SessionId) return;
        var request = pending.Request;
        RuntimeEvents.Append(session, new() { Kind = state == "Waiting" ? RuntimeEventKind.ApprovalRequired : RuntimeEventKind.ApprovalUsed,
            NativeType = "host_approval", NativeId = pending.Id, TaskId = request.TaskId, Provider = request.Provider,
            Title = request.Title, State = state, Detail = string.Join("\n", reason, "Risk: " + request.Risk,
                "Tool: " + request.ToolId, "Capability: " + request.Capability, "Target: " + request.Target,
                "Authorization scope: " + (request.SessionOnly ? "Session only" : request.CanRemember ? "Request or saved scope" : "Request only"))
                + (existingGrant is null ? "" : "\nExisting grant: " + existingGrant) });
    }
}
