using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Desktop;

public sealed record PendingRuntimeApproval(string Id, ApprovalRequest Request, string Project, string SessionId)
{
    /// <summary>When the person started being waited on, so the card can say how long it has been.</summary>
    public DateTimeOffset Since { get; init; } = DateTimeOffset.UtcNow;
}

public sealed partial class Workspace
{
    /// <summary>
    /// How long an approval may wait for an answer. An unanswered approval holds the request and is invisible to every other mechanism:
    /// the stall watchdog skips while a call is pending, and the elapsed budget exempts waiting time. Thirty minutes is longer than any
    /// ordinary absence and far shorter than leaving the program waiting overnight; a deny costs one click, because nothing has run.
    /// </summary>
    public static readonly TimeSpan ApprovalWaitLimit = TimeSpan.FromMinutes(30);

    /// <summary>What the person is told when an approval expires. It says what did not happen and what to do next.</summary>
    public static string ApprovalExpiredReason =>
        $"This approval expired after {ApprovalWaitLimit.TotalMinutes:0} minutes. Nothing ran. Ask again to retry.";

    private sealed record ApprovalGroup(PendingRuntimeApproval Item, List<TaskCompletionSource<ApprovalDecision>> Waiters);
    private readonly Dictionary<string, ApprovalGroup> _approvals = new();
    private readonly List<ScopedApproval> _temporaryApprovals = [];
    private string? _fullAccessProject;
    private int _fullAccessRevision;
    private bool _confirmingFullAccess;
    private const string ChatKey = "*conversation*";
    private readonly object _grantLock = new();
    /// <summary>
    /// The Full Access grants given in this app run: chat session id to its project path ("" for a chat without a project). This is the only
    /// place a chat's grant is read from: a saved chat's FullAccess flag records history and never grants anything when the chat is reopened.
    /// </summary>
    private readonly Dictionary<string, string> _chatGrants = new(StringComparer.Ordinal);
    /// <summary>Trust answers given in this app run, by folder. A run that started earlier reads these, not its own copy of the folder's profile.</summary>
    private readonly Dictionary<string, bool> _trustAnswers = new(StringComparer.Ordinal);
    /// <summary>Full Access is on for the open project (switch or trusted folder), or for a chat without a project (switch only).</summary>
    public FullAccessPolicy Access => FullAccessPolicy.For(FullAccessActive);
    public bool FullAccessActive => Session is { } session ? FullAccessFor(Project, session.Id)
        : FullAccessBase(Project) && DraftFullAccess;
    /// <summary>
    /// True when the open chat is parked on the person: a question with no answer, or an approval waiting for one. One rule, so every panel
    /// that says what the run is doing reads the same state and the run cannot read "Queued" in one place and "Needs your approval" in another.
    /// </summary>
    public bool OpenChatAwaitsThePerson => Session is { } session && (Question is not null
        || PendingApprovals.Any(item => item.SessionId == session.Id)
        // A chat loaded from disk has no live approval to read, so the record decides: the approval it saved is open until a decision
        // follows it. Without this the header said "Working" with a Stop and a clock over a chat that was waiting on the person since 08:48.
        // Only a chat this app owns can be waiting on the person. An ask recorded inside a run that nothing owns was closed by the stop,
        // and drawing it as answerable invites the person to answer a question whose run is gone.
        || (RunningSessionIds.Contains(session.Id) && Trex.Core.Sessions.SessionStore.HasOpenApproval(session)));

    /// <summary>
    /// The status the header may draw for a chat. A record whose owner process is gone is not Running, whatever it saved: the header runs the
    /// same ownership test the store runs when it marks a chat Interrupted, so a clock and a Stop can never be drawn for a run nothing owns. A
    /// chat waiting on the person reads as waiting, because that is what it is; any other saved chat that still says it is working reads Interrupted.
    /// </summary>
    public SessionStatus? DrawnStatus(Session? session, bool awaiting)
    {
        if (session is not { } saved) return null;
        if (RunningSessionIds.Contains(saved.Id)) return saved.Status;
        if (!SessionStatusText.IsActive(saved.Status)) return saved.Status;
        // A record nothing owns is Interrupted everywhere, header included: the stop closed whatever ask it had saved, so it is not a chat
        // waiting on the person. The body, the numbers column and the header take the one word from this.
        return SessionStatus.Interrupted;
    }

    /// <summary>
    /// Why a send here cannot start right now, as one line the composer shows. One folder runs one agent task at a time, so a second request
    /// in the same folder waits; the refusal used to be a toast that vanished, leaving a Send that did nothing with no reason left on screen.
    /// Empty when the folder is free. Computed from the running chats, so it clears by itself when that chat finishes.
    /// </summary>
    public string SendBlockedReason => Project is { } project && BackgroundRunInFolder(project.Path) is { } busy
        ? $"Another chat is still working in this folder ({busy.Title}). Your message is saved; press Send when that chat finishes."
        : "";

    /// <summary>The live grant of one chat in one project: the folder is trusted now, or the switch was turned on for that chat in this app run and not turned off since.</summary>
    private bool FullAccessFor(ProjectProfile? project, string sessionId) => FullAccessBase(project) && ChatGranted(sessionId, project);

    private static string PathKey(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('/', '\\');
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private bool Trusted(ProjectProfile? project)
    {
        if (project is null || string.IsNullOrWhiteSpace(project.Path)) return false;
        lock (_grantLock) return _trustAnswers.TryGetValue(PathKey(project.Path), out var answer) ? answer : project.Trusted;
    }

    /// <summary>
    /// Whether this chat holds a Full Access grant for <paramref name="project"/>. The grant is scoped to the folder it was given for: a chat granted
    /// access in a folder does not carry it into projectless work or into another folder, which is what the switch promises ("Full Access for this
    /// folder") and what clearing the project is expected to end.
    /// </summary>
    private bool ChatGranted(string sessionId, ProjectProfile? project)
    {
        if (sessionId.Length == 0) return false;
        lock (_grantLock) return _chatGrants.TryGetValue(sessionId, out var granted)
            && (project is null ? granted.Length == 0 : SessionStore.SamePath(granted, project.Path));
    }

    private void GrantChat(string sessionId, string project)
    {
        if (sessionId.Length == 0) return;
        lock (_grantLock) _chatGrants[sessionId] = project;
        SaveGrants();
    }

    /// <summary>A chat keeps the Full Access it was given until the person turns it off, also after T-Rex is closed or stops.</summary>
    private void SaveGrants()
    {
        lock (_grantLock) State.ChatGrants = new(_chatGrants, StringComparer.Ordinal);
        SaveState();
    }

    /// <summary>
    /// Ends Full Access for every chat of <paramref name="project"/>, open, saved or running in the background, or for every chat when it is null.
    /// A chat without a project is ended only by a revocation for every chat or for that chat itself (<paramref name="chat"/>).
    /// </summary>
    private void RevokeFullAccess(string? project, string? chat = null)
    {
        _fullAccessRevision++;
        _fullAccessProject = null;
        lock (_grantLock)
            foreach (var (id, path) in _chatGrants.ToArray())
                if (project is null || id == chat || SessionStore.SamePath(path, project)) _chatGrants.Remove(id);
        SaveGrants();
    }

    /// <summary>Ends Full Access for one chat and leaves every other chat's alone.</summary>
    private void RevokeChatGrant(string? chat)
    {
        _fullAccessRevision++;
        _fullAccessProject = null;
        lock (_grantLock) if (chat is null || !_chatGrants.Remove(chat)) return;
        SaveGrants();
    }

    /// <summary>"Always allow this command": the exact line, never a pattern.</summary>
    public void AlwaysAllowCommand(string command)
    {
        if (command.Length == 0 || Settings.Approvals.AlwaysAllowedCommands.Contains(command)) return;
        Settings.Approvals.AlwaysAllowedCommands.Add(command);
        SaveSettings();
    }

    /// <summary>
    /// Asks the user about one exact connection-test call that T-Rex cannot verify as read-only (the tool's name comes from the server).
    /// The question shows the server, tool, arguments and server fingerprint; nothing else is approved.
    /// </summary>
    public Task<bool> ConfirmConnectionTestCallAsync(Trex.Core.Connections.McpCallApproval call, CancellationToken token) =>
        Ui is not { } ui ? Task.FromResult(false)
            : Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ui.ConfirmAsync("Allow this test call?",
                $"To test the connection, T-Rex will call {call.ExactAction} once. T-Rex cannot verify what this tool does: its name and description come from the connected server. Allow only if you trust this server.",
                "Call it once", "Cancel"));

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

    /// <summary>The scope a saved approval covers, in the same words the approval prompt uses.</summary>
    private static string ScopeWords(ApprovalScope scope) => scope switch
    {
        ApprovalScope.Once => "Just this once",
        ApprovalScope.Task => "For this task",
        ApprovalScope.Session => "For this chat",
        ApprovalScope.Project => "For this project",
        ApprovalScope.ProviderInProject => "For this provider, in this project",
        ApprovalScope.AskEveryTime => "Ask every time",
        _ => "Denied",
    };

    /// <summary>The user's answer to "Do you trust this folder?". Trust is saved for this folder path; Restricted mode keeps every approval.</summary>
    public void SetFolderTrust(bool trusted)
    {
        if (Project is not { } project) return;
        project.Trusted = trusted;
        project.TrustDecided = true;
        lock (_grantLock) _trustAnswers[PathKey(project.Path)] = trusted;
        SaveProject(project);
        if (!trusted) RevokeFullAccess(project.Path);
        RuntimeChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    /// <summary>
    /// What turning Full Access on does, in the words of its confirmation. It is <see cref="FullAccessPolicy.GrantConfirmation"/> so the desktop
    /// and the terminal read one string instead of two copies.
    /// </summary>
    internal const string FullAccessConfirmation = FullAccessPolicy.GrantConfirmation;

    /// <summary>Why the Full Access switch cannot turn on, in plain words. Empty when it can.</summary>
    public string FullAccessBlockedReason => FullAccessPolicy.BlockedReason(Settings, Core.SafeMode, Project);

    public void SetProjectWriteAccess(bool allow)
    {
        if (Project is not { } project || Core.SafeMode || project.AllowWrites == allow) return;
        if (!allow) RevokeFullAccess(project.Path);
        project.AllowWrites = allow;
        SaveProject(project);
        RuntimeChanged?.Invoke();
    }

    public async Task SetFullAccessAsync(bool enabled)
    {
        if (!enabled)
        {
            // The switch is named for the project: turning it off ends it for every chat in the project, including requests running in the
            // background, and a trusted folder stops being trusted (otherwise the folder would keep Full Access on).
            if (Project is { } project)
            {
                if (Trusted(project)) SetFolderTrust(false);
                RevokeFullAccess(project.Path);
            }
            else RevokeFullAccess("", Session?.Id);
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
            var detail = FullAccessConfirmation + "\n\n" + (Project?.Path ?? "This chat (no project)");
            var accepted = ui is MainWindow window
                ? await window.Dialogs.ShowAsync(title, Trex.Desktop.Ui.Kit.Selectable(detail, "body"),
                    ["Enable Full Access", "Cancel"], defaultIndex: 1) == 0
                : await ui.ConfirmAsync(title, detail, "Enable Full Access", "Cancel");
            if (!accepted || _fullAccessRevision != revision || FullAccessBlockedReason.Length > 0) return;
            _fullAccessProject = Project?.Path ?? ChatKey;
            if (Session is { } owner)
            {
                owner.FullAccess = true; GrantChat(owner.Id, Project?.Path ?? "");
                // Questions already waiting in this chat are answered yes: the person just said yes to everything.
                foreach (var waiting in PendingApprovals.Where(item => item.SessionId == owner.Id).ToArray()) ResolveApproval(waiting.Id, ApprovalScope.Once);
            }
            RuntimeChanged?.Invoke();
        }
        finally { _confirmingFullAccess = false; }
    }

    /// <summary>Clears the switch of a chat that has not started yet. A plain project switch leaves every chat's grant alone.</summary>
    private void ClearDraftFullAccess()
    {
        _fullAccessRevision++;
        _fullAccessProject = null;
    }

    /// <summary>Turning off "Write project files" for every project ends every Full Access grant, not only the open chat's.</summary>
    public void RevokeFullAccessEverywhere()
    {
        RevokeFullAccess(null);
        RuntimeChanged?.Invoke();
    }

    /// <summary>Lets the grant read the session that the engine creates after the grant is captured.</summary>
    private sealed class GrantOwner { public Session? Session; }

    /// <summary>
    /// The Full Access grant of one run. It follows that run's own chat, not the chat on screen, so a run keeps its access
    /// while the user looks at another chat. It reads the live grant: turning the switch off for the project, untrusting the folder,
    /// or any other revocation ends it for a run in the background too.
    /// </summary>
    private Func<bool>? CaptureNativeWorkspaceGrant(ProjectProfile profile, GrantOwner owner)
    {
        var project = Project;
        if (project is not null && !SessionStore.SamePath(profile.Path, project.Path)) return null;
        var atStart = FullAccessActive;
        // A chat without a project runs in its own T-Rex workspace folder, but its grant is stored with no folder: asking about the
        // workspace path found nothing, so the switch showed on and the agents still got the restricted mode.
        var grantedProject = project is null ? null : profile;
        // Read live on every agent call, so turning the switch on while the run works reaches its next call, and off ends it.
        return () => owner.Session is { } session ? FullAccessFor(grantedProject, session.Id) : atStart && FullAccessBase(grantedProject);
    }

    private void RecordPreflightApproval(string id, string origin, string state, string operation,
        string authorizationScope, string reason) =>
        Core.Log.Write("desktop_preflight_approval", new { id, origin, state, operation, authorizationScope, existingGrant = "None applicable", reason });

    public IReadOnlyList<ScopedApproval> ScopedApprovals => Settings.Approvals.Saved.Concat(_temporaryApprovals).ToArray();
    public IReadOnlyList<PendingRuntimeApproval> PendingApprovals => _approvals.Values.Select(value => value.Item).ToArray();

    /// <summary>The request an approval comes from: its project ("" for a chat without one), that project's profile, and the chat that owns the run.</summary>
    private sealed record ApprovalOrigin(ProjectProfile? Profile, string Project, GrantOwner Owner);

    /// <summary>
    /// The engine host of one request. Approvals it raises are attributed to that request's own chat and project and decided under
    /// that chat's grant, also while the request runs in the background and another project is on screen.
    /// </summary>
    private sealed class RequestHost(Workspace workspace, ApprovalOrigin origin) : IEngineHost
    {
        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
            workspace.InlineApprovalAsync(request, cancellationToken, origin);
        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken) =>
            workspace.AskUserAsync(question, cancellationToken);
    }

    /// <summary>The live session of a chat on screen or running in the background; null for any other chat.</summary>
    private Session? LiveSession(string sessionId) =>
        sessionId.Length == 0 ? null
        : Session is { } shown && shown.Id == sessionId ? shown
        : _parked.TryGetValue(sessionId, out var run) ? run.Engine.Session : null;

    private async Task<ApprovalDecision> InlineApprovalAsync(ApprovalRequest request, CancellationToken token, ApprovalOrigin? origin = null)
    {
        var completion = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Without an origin (the window's own calls) the approval belongs to what is on screen.
        var item = new PendingRuntimeApproval(request.DecisionId, request, origin?.Project ?? Project?.Path ?? "",
            origin?.Owner.Session?.Id ?? Session?.Id ?? "");
        using var registration = token.Register(() =>
        {
            // The run is being stopped, not answered: say so, so nothing downstream records a refusal the person never gave.
            completion.TrySetResult(ApprovalDecision.Stopped);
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
            // A request running in the background keeps its own approvals: they wait for its chat instead of being refused.
            var background = _parked.ContainsKey(item.SessionId);
            if (Ui is null || !background && (item.SessionId != (Session?.Id ?? "")
                || (item.Project.Length == 0 ? Project is not null : Project is null || !SessionStore.SamePath(item.Project, Project.Path))))
            { completion.TrySetResult(ApprovalDecision.Deny); return; }
            var grants = ScopedApprovals.Where(grant => grant.Matches(request, item.Project, item.SessionId)).ToArray();
            var profile = origin is null ? Project : origin.Profile;
            var safeWorkspace = !Core.SafeMode && Settings.Approvals.Mode == ApprovalMode.AlwaysApproveSafeWorkspace
                && profile is { AlwaysApproveSafeWorkspace: true, AllowWrites: not false }
                && Settings.Permissions.WriteProject && request.Risk == ApprovalRisk.WorkspaceWrite
                && request.Capability == "write-project" && SessionStore.SamePath(request.Target, item.Project);
            var askEveryTime = grants.Any(grant => grant.Scope == ApprovalScope.AskEveryTime);
            var fullAccess = origin is null ? FullAccessActive : FullAccessFor(origin.Profile, item.SessionId);
            var outcome = HostApprovalPolicy.Decide(request, askEveryTime, fullAccess, safeWorkspace,
                savedGrant: Settings.Approvals.Mode != ApprovalMode.AskEveryTime && grants.Length > 0, Core.Packages.CorePrograms());
            if (!token.IsCancellationRequested && outcome != HostApprovalPolicy.Outcome.Ask)
            {
                var title = outcome switch
                {
                    HostApprovalPolicy.Outcome.CoreProgram => "Allowed: a program T-Rex trusts",
                    HostApprovalPolicy.Outcome.InternalReversible => "Allowed: work in the project that can be undone",
                    HostApprovalPolicy.Outcome.WorkspacePolicy => "Allowed by this project's settings",
                    HostApprovalPolicy.Outcome.SavedGrant => "Allowed by a saved approval",
                    _ => "Allowed by Full Access",
                };
                var detail = outcome == HostApprovalPolicy.Outcome.SavedGrant
                    ? $"{request.Title} · {ScopeWords(grants[0].Scope)} · {(grants[0].Label.Length > 0 ? grants[0].Label : "Approved task capabilities")} · {grants[0].Project}"
                    : $"{request.Title} · {request.CapabilityLabel} · {item.Project}";
                if (completion.TrySetResult(ApprovalDecision.Allow) && LiveSession(item.SessionId) is { } session)
                    RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalUsed, Title = title, Detail = detail, TaskId = request.TaskId, State = "Allowed" });
                RuntimeChanged?.Invoke();
                return;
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
            // The one wait that needs its own limit: nobody else is watching it.
            var expiry = new CancellationTokenSource();
            _ = ExpireApprovalAsync(item, completion, expiry.Token);
            _ = completion.Task.ContinueWith(_ => { try { expiry.Cancel(); } catch (ObjectDisposedException) { } }, TaskScheduler.Default);
            var reason = Settings.Approvals.Mode == ApprovalMode.AskEveryTime || grants.Any(grant => grant.Scope == ApprovalScope.AskEveryTime)
                ? "An explicit ask-every-time rule applies." : "No saved rule covers this, so T-Rex is asking.";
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

    /// <summary>
    /// Allows every routine item of an approval checklist once. Sensitive and unclassified items are never part of "Approve all":
    /// they stay pending and are approved one by one.
    /// </summary>
    public void ApproveRoutine(IEnumerable<string> ids)
    {
        foreach (var id in ids.ToArray())
            if (_approvals.TryGetValue(id, out var pending) && pending.Item.Request.Routine) ResolveApproval(id, ApprovalScope.Once);
    }

    public void DenyAll(IEnumerable<string> ids)
    {
        foreach (var id in ids.ToArray()) ResolveApproval(id, ApprovalScope.Deny);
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
        Core.Log.Write("approval_decision", new { id, scope = scope.ToString(), pending = _approvals.ContainsKey(id) });
        if (!_approvals.Remove(id, out var pending)) return;
        if (pending.Waiters.All(waiter => waiter.Task.IsCompleted)) { RuntimeChanged?.Invoke(); return; }
        var item = pending.Item;
        // A request running in the background is answered in its own chat and project, whatever is on screen; a saved choice goes to its project.
        var background = _parked.ContainsKey(item.SessionId);
        var sameProject = background || (item.Project.Length == 0 ? Project is null : Project is not null && SessionStore.SamePath(item.Project, Project.Path));
        var sameSession = background || item.SessionId == (Session?.Id ?? "");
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

    /// <summary>
    /// Resolves an approval nobody answered as a deny, with a reason the person can see, and marks the old waiting record expired so no row
    /// keeps claiming that someone is being asked. Nothing has run, so the cost of expiring is one click to ask again.
    /// </summary>
    private async Task ExpireApprovalAsync(PendingRuntimeApproval item, TaskCompletionSource<ApprovalDecision> completion, CancellationToken token)
    {
        try { await Task.Delay(ApprovalWaitLimit, token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        App.Post(() =>
        {
            if (!completion.TrySetResult(ApprovalDecision.Deny)) return;
            if (_approvals.TryGetValue(item.Id, out var group))
            {
                group.Waiters.Remove(completion);
                if (group.Waiters.Count == 0) _approvals.Remove(item.Id);
            }
            RecordPendingApproval(item, "Expired", ApprovalExpiredReason);
            if (LiveSession(item.SessionId) is { } session)
                lock (session) session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Warning, Text = ApprovalExpiredReason });
            RuntimeChanged?.Invoke(); SessionChanged?.Invoke();
        });
    }

    private void RecordPendingApproval(PendingRuntimeApproval pending, string state, string reason, string? existingGrant = null)
    {
        if (LiveSession(pending.SessionId) is not { } session) return;
        var request = pending.Request;
        var detail = string.Join("\n", reason, "Risk: " + request.Risk,
            "Tool: " + request.ToolId, "What it does: " + request.Capability, "Target: " + request.Target,
            "How long it lasts: " + (request.SessionOnly ? "Session only" : request.CanRemember ? "Request or saved scope" : "Request only"))
            + (existingGrant is null ? "" : "\nSaved rule: " + existingGrant);
        if (state == "Waiting")
        {
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalRequired, NativeType = "host_approval", NativeId = pending.Id,
                TaskId = request.TaskId, Provider = request.Provider, Title = request.Title, State = state, Detail = detail });
            return;
        }
        // An answered approval retires the row that said someone was being asked, so no list shows a wait that is over.
        RuntimeEvents.Resolve(session, pending.Id, state, detail, request.Title, request.TaskId, request.Provider);
    }
}
