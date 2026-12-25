using Trex.Core.Memory;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Skills;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed record LiveWorkEvent(DateTimeOffset At, string Agent, AgentActivity Activity);

/// <summary>
/// The desktop app's controller: current project, the running request, live
/// collections for the views, discovery results and user prompts. All events
/// are raised on the UI thread.
/// </summary>
public sealed partial class Workspace : IEngineHost
{
    private CancellationTokenSource? _cancel;
    /// <summary>Cancelled when the workspace shuts down, so background waits (a sign-in poll) never outlive it.</summary>
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _signInWatch;
    /// <summary>The run task of the front request and of every parked one, by session id, so closing can wait for their last write.</summary>
    private readonly Dictionary<string, Task> _runTasks = new(StringComparer.Ordinal);
    private bool _shutdown;
    private readonly object _modelRefreshLock = new();
    private readonly Dictionary<string, ModelRefreshOperation> _modelRefreshes = new(StringComparer.OrdinalIgnoreCase);
    private bool _restoringDraftAttachments;
    private string[] _draftAttachmentSnapshot = [];
    private TaskCompletionSource<string?>? _answer;
    private System.Timers.Timer? _draftTimer;
    private readonly bool _primaryState;
    private readonly SideThreadScope? _side;

    /// <summary>Set when this workspace holds a side thread of another chat: it shares that chat's folder and never touches the folder's last chat or draft.</summary>
    public bool IsSideThread => _side is not null;

    /// <summary>The first session of the chat that is open here: what a side thread opened from it is tied to.</summary>
    public string ConversationRootId => Thread.Count > 0 ? Thread[0].Id : Session?.Id ?? "";

    public Workspace(TrexCore core, string? projectPath = null, SideThreadScope? side = null)
    {
        Core = core;
        _side = side;
        // First subscribers, so every other handler sees the new team.
        SettingsChanged += InvalidateMembers; ProjectChanged += InvalidateMembers; ScanChanged += InvalidateMembers;
        _primaryState = projectPath is null && side is null;
        State = _primaryState ? core.SettingsStore.LoadState() : new AppState { Project = projectPath ?? "" };
        foreach (var (chat, folder) in State.ChatGrants) _chatGrants[chat] = folder;
        ComposerChatId = NewChatId();
        var selectedPath = projectPath ?? (State.Project.Length > 0 ? State.Project : core.Settings.LastProject);
        // A side thread works in the very profile of the chat it belongs to, so a grant given there holds here too.
        if (side is not null) Project = side.Project;
        else if (selectedPath.Length > 0 && Directory.Exists(selectedPath)) Project = core.SettingsStore.LoadProject(selectedPath);
        if (Project is { } initial) State.ChatMode = initial.ChatMode;
        if (side is null) RestoreDraftAttachments(Project?.DraftAttachments ?? State.DraftAttachments);
        _draftAttachmentSnapshot = PendingAttachments.ToArray();
        PendingAttachments.CollectionChanged += (_, _) =>
        {
            if (_restoringDraftAttachments) return;
            if (PendingAttachments.Count > Trex.Core.Attachments.AttachmentService.MaxFiles)
            {
                _restoringDraftAttachments = true;
                try { while (PendingAttachments.Count > Trex.Core.Attachments.AttachmentService.MaxFiles) PendingAttachments.RemoveAt(PendingAttachments.Count - 1); }
                finally { _restoringDraftAttachments = false; }
            }
            _draftAttachmentSnapshot = PendingAttachments.Take(Trex.Core.Attachments.AttachmentService.MaxFiles).ToArray();
            SaveState();
        };
        LoadSkillOverrides();
        Scan = core.Discovery.LoadCached();
        // "Trust this session" lasts until T-Rex restarts.
        if (Settings.Approvals.Mode == ApprovalMode.TrustSession) { Settings.Approvals.Mode = ApprovalMode.Smart; core.SaveSettings(Settings); }
        Mode = Enum.TryParse<ChatMode>(State.ChatMode, true, out var mode) ? mode : ChatMode.Auto;
        if (side is not null) { }
        else if (Project?.LastSessionId is { Length: > 0 } last && Core.Sessions.Load(last) is { } previous) ShowSession(previous);
        else if (Project is null && State.LastChatSessionId is { Length: > 0 } chat && Core.Sessions.Load(chat) is { Projectless: true } conversation) ShowSession(conversation);
        if (Session is null && side is null) ResumeDraftChat();
        ProjectChanged += UpdateGraphWatch;
        SettingsChanged += UpdateGraphWatch;
        ConnectionsChanged += UpdateGraphWatch;
        UpdateGraphWatch();
    }

    /// <summary>Composer mode: Auto, Ask, Plan or Build.</summary>
    public ChatMode Mode { get; private set; }
    public event Action? ModeChanged;

    public void SetMode(ChatMode mode)
    {
        Mode = mode;
        State.ChatMode = mode.ToString();
        SaveState();
        ModeChanged?.Invoke();
    }

    public void SetApprovalMode(ApprovalMode mode)
    {
        if (mode == ApprovalMode.AskEveryTime) RevokeFullAccess(null);
        Settings.Approvals.Mode = mode;
        SaveSettings();
    }

    /// <summary>Earlier turns of the conversation shown in Home (oldest first), not including <see cref="Session"/>.</summary>
    public List<Session> Thread { get; } = [];

    /// <summary>Loads earlier turns by following "continued from" links.</summary>
    private void LoadThread(Session session)
    {
        // Re-showing a conversation must keep the earlier turn instances Home already built views for. Loading fresh
        // copies from disk would rebuild every earlier answer and drop its expansion and the reader's text selection.
        var shown = Thread.ToDictionary(turn => turn.Id, StringComparer.Ordinal);
        Thread.Clear();
        var id = session.ContinuedFrom;
        var seen = new HashSet<string>();
        while (session.ClonedFrom.Length == 0 && id.Length > 0 && seen.Add(id) && (shown.GetValueOrDefault(id) ?? Core.Sessions.Load(id)) is { } earlier
            && SameConversationScope(session, earlier))
        {
            Thread.Insert(0, earlier);
            if (earlier.ClonedFrom.Length > 0) break;
            id = earlier.ContinuedFrom;
        }
    }

    /// <summary>Returns the current conversation's validated continuation chain, oldest first.</summary>
    public IReadOnlyList<Session> ConversationGraphTurns(Session current)
    {
        if (current.ClonedFrom.Length > 0) return [current];
        var earlier = Thread.ToDictionary(turn => turn.Id, StringComparer.Ordinal);
        var turns = new List<Session> { current };
        var seen = new HashSet<string>(StringComparer.Ordinal) { current.Id };
        var child = current;
        while (child.ContinuedFrom.Length > 0 && child.ClonedFrom.Length == 0 && seen.Add(child.ContinuedFrom))
        {
            var parent = earlier.GetValueOrDefault(child.ContinuedFrom) ?? Core.Sessions.Load(child.ContinuedFrom);
            if (parent is null || parent.Id != child.ContinuedFrom || !SameConversationScope(current, parent)) break;
            turns.Add(parent);
            child = parent;
        }
        turns.Reverse();
        return turns;
    }

    /// <summary>Gets graph preferences isolated to this project's canonical path and conversation root.</summary>
    public CollaborationGraphState ConversationGraphState(Session current)
    {
        var turns = ConversationGraphTurns(current);
        var root = turns[0];
        var projectPath = root.Project.Length == 0 ? "<missing>" : Path.GetFullPath(root.Project).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) projectPath = projectPath.ToUpperInvariant();
        var scope = root.Projectless ? "projectless" : "project:" + projectPath;
        var keyMaterial = scope + "\nconversation:" + root.Id;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial)));
        if (!State.ConversationGraphs.TryGetValue(key, out var graph))
        {
            // Migrate the pre-conversation single graph preference into the first restored canvas.
            graph = State.ConversationGraphs.Count == 0 ? State.CollaborationGraph : new CollaborationGraphState();
            State.ConversationGraphs[key] = graph;
            while (State.ConversationGraphs.Count > 32)
                State.ConversationGraphs.Remove(State.ConversationGraphs.Keys.First(candidate => candidate != key));
        }
        State.CollaborationGraph = graph; // Preserve the legacy last-view property for existing consumers.
        return graph;
    }

    private static bool SameConversationScope(Session left, Session right)
    {
        if (left.Projectless != right.Projectless) return false;
        if (left.Projectless && left.Project.Length == 0 && right.Project.Length == 0) return true;
        if (left.Project.Length == 0 || right.Project.Length == 0) return false;
        return SessionStore.SamePath(left.Project, right.Project);
    }

    /// <summary>What the next turn should know about this conversation: the last few requests and answers.</summary>
    public static string ConversationContext(IEnumerable<Session> turns)
    {
        var all = turns.ToList();
        // A compacted conversation sends its summary instead of the turns it covers.
        var compacted = all.FindLastIndex(turn => turn.CompactedSummary.Length > 0);
        var summary = compacted >= 0 ? "CONVERSATION SUMMARY (earlier turns, compacted):\n" + all[compacted].CompactedSummary + "\n\n" : "";
        var recent = compacted >= 0 ? all.Skip(compacted + 1) : all;
        var lines = recent.TakeLast(4).Select(turn => $"User: {turn.Request}\nTrex ({turn.Mode}, {SessionStatusText.Label(turn.Status)}): {Shorten(turn.Outcome?.Reason ?? turn.Outcome?.Headline ?? "", 700)}"
            + (turn.PartialResponse.Length > 0 ? "\nIncomplete provider response: " + Shorten(turn.PartialResponse, 1400) : ""));
        return summary + string.Join("\n\n", lines);
    }

    /// <summary>
    /// Compacts this conversation's context: the saved turns are replaced by a short summary on the latest turn.
    /// Files, results and history stay exactly as saved; only what the next request carries as context shrinks.
    /// </summary>
    public bool CompactContext()
    {
        if (IsRunning || Session is not { } current) return false;
        var turns = Thread.Where(turn => turn.Id != current.Id).Append(current).ToList();
        var summary = ContextBreakdown.Summarize(turns);
        if (summary.Length == 0) return false;
        current.CompactedSummary = summary;
        current.CompactedAt = DateTimeOffset.UtcNow;
        if (!Core.Sessions.Save(current)) { Ui?.Toast("Could not compact", "The conversation could not be saved.", ToastKind.Error); return false; }
        SessionChanged?.Invoke();
        return true;
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "...";

    // ------------------------------------------------------------ local web

    private Trex.Core.Runtime.LocalWebServer? _web;

    /// <summary>Serves the project on http://127.0.0.1 (started on first use, one server per project).</summary>
    public Trex.Core.Runtime.LocalWebServer? LocalServer(string root)
    {
        try
        {
            if (_web is not null && string.Equals(_web.Root, Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return _web;
            var old = _web;
            _web = Trex.Core.Runtime.LocalWebServer.Start(root);
            if (old is not null) _ = old.DisposeAsync().AsTask();
            Core.Log.Write("local_web_started", new { port = _web.Port });
            return _web;
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            Core.Log.Error("local_web_failed", ex);
            return null;
        }
    }

    public TrexCore Core { get; }
    public TrexSettings Settings => Core.Settings;
    public AppState State { get; }
    public ProjectProfile? Project { get; private set; }
    public DiscoveryResult? Scan { get; private set; }
    public bool Scanning { get; private set; }
    public RequestEngine? Engine { get; private set; }
    private Func<IReadOnlyList<TeamMember>>? _teamNow;
    public Session? Session { get; private set; }
    public bool IsRunning => Engine is not null;
    public PendingQuestion? Question { get; private set; }
    public bool Offline { get; set; }

    public ObservableCollection<AgentMessage> Messages { get; } = [];
    public ObservableCollection<TimelineEntry> Timeline { get; } = [];
    public ObservableCollection<LiveWorkEvent> LiveEvents { get; } = [];
    public ObservableCollection<TaskItem> Tasks { get; } = [];
    /// <summary>Files the user attached in the composer, not yet sent (original paths).</summary>
    public ObservableCollection<string> PendingAttachments { get; } = [];
    /// <summary>Persistent manual skill choices for the active project or projectless conversation. Empty = Auto.</summary>
    public Dictionary<string, bool> SkillOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    public event Action? RequestSkillsChanged;

    public void SetSkillOverride(string id, bool? choice)
    {
        if (choice is { } value) SkillOverrides[id] = value; else SkillOverrides.Remove(id);
        SaveSkillOverrides();
        RequestSkillsChanged?.Invoke();
    }

    public void ResetSkillOverrides() { SkillOverrides.Clear(); SaveSkillOverrides(); RequestSkillsChanged?.Invoke(); }

    /// <summary>Skills switched off while this run is live. A skill switched off stops being given to agents from the next dispatch on.</summary>
    public HashSet<string> RunSkillsOff { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Installs a catalog skill the planner chose during a request (the user has just allowed it) and returns it ready to supply. The files
    /// come from the catalog's pinned source and every SHA-256 is checked, the same install the Skills page runs.
    /// </summary>
    private async Task<CandidateInstall?> InstallCatalogSkillAsync(string id, CancellationToken token)
    {
        var manifest = Core.Skills.Catalog().Skills.FirstOrDefault(skill => skill.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (manifest is null) return null;
        var installed = await Core.Skills.InstallAsync(manifest, null, null, token).ConfigureAwait(false);
        var contexts = new List<SkillContext>();
        var servers = new List<McpServerSpec>();
        Core.Skills.AddApproved(installed, contexts, servers);
        Avalonia.Threading.Dispatcher.UIThread.Post(NotifyConnectionsChanged);
        return contexts.Count + servers.Count == 0 ? null : new(contexts.FirstOrDefault(), servers.FirstOrDefault());
    }
    public event Action? RunSkillsChanged;

    /// <summary>
    /// Switches one skill off for the rest of the run. A run has already chosen its skills, so this is the only change Home offers
    /// while it runs; switching a skill on stays in the composer's Skills picker, where the next request reads it.
    /// </summary>
    public void SwitchSkillOffForRun(string skillId)
    {
        if (skillId.Length == 0 || !RunSkillsOff.Add(skillId)) return;
        Core.Log.Write("skill_off_for_run", new { skill = skillId, session = Session?.Id ?? "" });
        RunSkillsChanged?.Invoke();
    }

    public void ReplaceSkillOverrides(IReadOnlyDictionary<string, bool> choices)
    {
        SkillOverrides.Clear();
        foreach (var (id, add) in choices) SkillOverrides[id] = add;
        SaveSkillOverrides();
        RequestSkillsChanged?.Invoke();
    }

    /// <summary>Skill choices belong to one conversation: they load from the chat that is open, and a new chat starts with none.</summary>
    private void LoadSkillOverrides()
    {
        SkillOverrides.Clear();
        foreach (var (id, enabled) in Session?.SkillOverrides ?? new Dictionary<string, bool>()) SkillOverrides[id] = enabled;
        LoadChatAgents();
        RequestSkillsChanged?.Invoke();
    }

    // ------------------------------------------------------------ per-chat agents and models

    /// <summary>Agents chosen for the chat on screen; null means the usual agents of the project or app. It loads from the open chat, and a new chat starts with none.</summary>
    public HashSet<string>? ChatAgents { get; private set; }

    /// <summary>Models chosen for the chat on screen (agent id to model id).</summary>
    public Dictionary<string, string> ChatModels { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event Action? ChatAgentsChanged;

    private void LoadChatAgents()
    {
        ChatAgents = Session?.AgentIds is { Count: > 0 } ids ? new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase) : null;
        ChatModels.Clear();
        foreach (var (id, model) in Session?.AgentModels ?? new Dictionary<string, string>()) ChatModels[id] = model;
        ChatAgentsChanged?.Invoke();
    }

    /// <summary>True when <paramref name="agentId"/> takes part in the chat on screen.</summary>
    public bool UsesAgentInChat(string agentId) => ChatAgents is null || ChatAgents.Contains(agentId);

    /// <summary>Turns one agent on or off for this chat only. The last agent cannot be turned off.</summary>
    public void SetChatAgent(string agentId, bool use, IEnumerable<string> allAgentIds)
    {
        var current = ChatAgents ?? new HashSet<string>(allAgentIds, StringComparer.OrdinalIgnoreCase);
        if (use) current.Add(agentId);
        else if (current.Count > 1) current.Remove(agentId);
        else { Ui?.Toast("Keep one agent", "A chat needs at least one agent.", ToastKind.Info); return; }
        ChatAgents = current.SetEquals(allAgentIds) ? null : current;
        SaveChatAgents();
    }

    /// <summary>Picks the model of one agent for this chat only. Empty returns to the agent's saved model.</summary>
    public void SetChatModel(string agentId, string model)
    {
        if (model.Length == 0) ChatModels.Remove(agentId); else ChatModels[agentId] = model;
        SaveChatAgents();
    }

    private void SaveChatAgents()
    {
        // Before the first message there is no chat to store them on; they are copied onto it when it starts.
        if (Session is { } session)
        {
            session.AgentIds = ChatAgents?.ToList();
            session.AgentModels = ChatModels.Count > 0 ? new Dictionary<string, string>(ChatModels, StringComparer.OrdinalIgnoreCase) : null;
            if (!IsRunning) Core.Sessions.Save(session);
        }
        InvalidateMembers();
        if (IsRunning && Engine is { } engine && _teamNow is { } team && ReferenceEquals(engine.Session, Session))
            try { if (team() is { Count: > 0 } next) engine.SetTeam(next); }
            catch (InvalidOperationException ex) { Ui?.Toast("The running task keeps its agents", ex.Message, ToastKind.Info); }
        ChatAgentsChanged?.Invoke();
    }

    private void SaveSkillOverrides()
    {
        // Before the first message there is no chat to store them on; they are copied onto it when it starts.
        if (Session is not { } session) return;
        session.SkillOverrides = new Dictionary<string, bool>(SkillOverrides, StringComparer.OrdinalIgnoreCase);
        if (!IsRunning) Core.Sessions.Save(session);
    }
    /// <summary>Project text when the last request started (memory only), for line diffs after it finished.</summary>
    public Trex.Core.Projects.TextBaseline? LastBaseline { get; private set; }
    public Trex.Core.Projects.TextBaseline? Baseline => Engine?.Baseline ?? LastBaseline;

    /// <summary>Skills the team or department pinned. They are only shown to the planning model as suggestions; nothing is chosen from the wording of a message.</summary>
    public IReadOnlyList<string> SuggestedSkills(string draft)
    {
        var team = Trex.Core.Teams.DepartmentCustomization.Resolve(Settings, Project);
        var candidates = SkillSelection.Candidates(Core.Skills.Installed(), Project?.Skills, SkillOverrides).Select(skill => skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SkillSelection.Suggestions(Trex.Core.Teams.DepartmentCustomization.SkillPins(Settings, team)).Where(candidates.Contains).ToList();
    }

    /// <summary>Skills the next request uses for every task: the user's own choices. The planner picks any others per task.</summary>
    public IReadOnlyList<Trex.Core.Skills.InstalledSkill> EffectiveSkills(string draft = "")
    {
        var installed = Core.Skills.Installed();
        var ids = SkillSelection.Resolve(installed, SkillContext(draft), SkillOverrides);
        // A skill whose files no longer match what was installed is not supplied, so it is not counted as on either.
        return installed.Where(skill => ids.Contains(skill.Id) && Core.Skills.IntegrityProblem(skill) is null).ToList();
    }

    private string SkillContext(string request) => request + " " + string.Join(" ", PendingAttachments.Select(Path.GetFileName));

    /// <summary>Connections, recomputed on demand (programs and skills change while T-Rex runs).</summary>
    public IReadOnlyList<Trex.Core.Connections.ConnectionItem> Connections()
    {
        var editors = Scan?.Items.Where(item => item.Kind == Trex.Core.Agents.DiscoveredKind.Ide && item.Status == Trex.Core.Agents.AgentStatus.DetectedUnsupported && item.Location.Length > 0 && Trex.Core.Agents.Editors.IsEditor(item.Id))
            .ToDictionary(item => item.Id, item => item.Location) ?? new Dictionary<string, string>();
        var ollamaReady = Readiness("ollama") == Trex.Core.Agents.AgentReadiness.InstalledReady && Settings.EnabledAgents.Contains("ollama");
        return Core.Connections.Build(editors, GhSignedIn, ollamaReady);
    }

    /// <summary>Result of "gh auth status" (null until checked).</summary>
    public bool? GhSignedIn { get; private set; }
    private bool _checkingConnectionAuth;
    private DateTimeOffset _lastConnectionAuthCheck;
    private bool _connectionAuthNeedsAttention = true;
    public event Action? ConnectionsChanged;
    public void NotifyConnectionsChanged() => ConnectionsChanged?.Invoke();

    public async Task CheckGitHubCliAsync()
    {
        if (Core.Platform.FindExecutable("gh") is not { } gh) { GhSignedIn = null; return; }
        var result = await Core.Runner.RunAsync(new Trex.Core.Runtime.ProcessRequest { FileName = gh, Arguments = ["auth", "status"], WorkingDirectory = Core.Platform.Paths.DataRoot, Timeout = TimeSpan.FromSeconds(20), Label = "GitHub CLI sign-in check" });
        GhSignedIn = result.Outcome == Trex.Core.Runtime.ProcessOutcome.Ok;
        ConnectionsChanged?.Invoke();
    }
    /// <summary>Attachments of the current request, as prepared by T-Rex.</summary>
    public IReadOnlyList<Trex.Core.Attachments.Attachment> LastAttachments { get; private set; } = [];
    /// <summary>The teams Auto picked for the running request, shown in the live work header.</summary>
    public string AutoTeamLabel { get; private set; } = "";
    /// <summary>The files that were attached to the chat that just closed, so a new chat can offer them back.</summary>
    public IReadOnlyList<string> LastChatAttachments { get; private set; } = [];
    public Dictionary<string, AgentLiveState> AgentStates { get; } = new();

    /// <summary>Set by the main window: shows dialogs, notifications and prompts.</summary>
    public IWorkspaceUi? Ui { get; set; }

    public event Action? ProjectChanged;
    public event Action? ScanChanged;
    public event Action? SessionChanged;
    public event Action<Session>? RequestFinished;
    public event Action<AgentLiveState>? AgentChanged;
    public event Action? SettingsChanged;

    // ------------------------------------------------------------ projects

    /// <summary>
    /// Switches this window to <paramref name="path"/>, in place. A second window is only opened when the user asks
    /// for one (<see cref="OpenProjectInNewWindow"/>); opening a project must not spawn one silently.
    /// </summary>
    public void OpenProject(string path)
    {
        if (!Directory.Exists(path)) { Ui?.Toast("Folder not found", "This project's folder is not where it was. On the Projects page, choose \"Find this folder again...\" to point T-Rex at it.", ToastKind.Error); return; }
        if (IsRunning && Project?.Path != path) { Ui?.Toast("A request is running", "Open the other project in a new window.", ToastKind.Info); return; }
        SaveState(); // Save the outgoing project's or projectless draft before replacing its owner.
        var profile = Core.SettingsStore.LoadProject(path);
        profile.LastOpened = DateTimeOffset.UtcNow;
        Core.SettingsStore.SaveProject(profile);
        Core.SettingsStore.AddRecentProject(Core.Settings, profile.Path);
        Core.SaveSettings(Core.Settings);
        if (Project is null || !SessionStore.SamePath(Project.Path, profile.Path)) ClearDraftFullAccess();
        Project = profile;
        State.ChatMode = profile.ChatMode;
        // The outgoing project's files must not follow the switch, and starting a new chat clears the set, so the
        // incoming project's draft is held here and put back once the session is settled.
        var incomingDraft = profile.DraftAttachments.ToList();
        RestoreDraftAttachments([]);
        Mode = Enum.TryParse<ChatMode>(State.ChatMode, true, out var mode) ? mode : ChatMode.Auto;
        if (profile.LastSessionId.Length > 0 && Core.Sessions.Load(profile.LastSessionId) is { } previous) ShowSession(previous);
        else ClearSession();
        RestoreDraftAttachments(incomingDraft);
        LoadSkillOverrides();
        State.Project = profile.Path;
        SaveState();
        using (PerfDiagnostics.Time("ev.ProjectChanged")) ProjectChanged?.Invoke();
    }

    /// <summary>
    /// Points an existing project at a new folder and keeps every setting it has. Used when the folder was moved or
    /// renamed and the stored path no longer exists; without it the only route is deleting the project and rebuilding it.
    /// </summary>
    public bool RepointProject(ProjectProfile profile, string newPath)
    {
        if (!Directory.Exists(newPath)) { Ui?.Toast("Folder not found", "Choose the folder that holds this project now.", ToastKind.Error); return false; }
        var oldPath = profile.Path;
        var wasOpen = Project is { } open && Trex.Core.Sessions.SessionStore.SamePath(open.Path, oldPath);
        profile.Path = newPath;
        Core.SettingsStore.SaveProject(profile);
        Core.SettingsStore.AddRecentProject(Core.Settings, newPath);
        Core.SaveSettings(Core.Settings);
        // Switching writes the outgoing project's profile again, so the old file is removed after the switch, not before.
        if (wasOpen) OpenProject(newPath);
        if (!Trex.Core.Sessions.SessionStore.SamePath(oldPath, newPath)) Core.SettingsStore.RemoveProject(oldPath);
        using (PerfDiagnostics.Time("ev.ProjectChanged")) ProjectChanged?.Invoke();
        return true;
    }

    /// <summary>Opens a project in its own window and leaves this one on the project it already has.</summary>
    public void OpenProjectInNewWindow(string path)
    {
        if (!Directory.Exists(path))
        {
            Ui?.Toast("Folder not found", Trex.Core.Runtime.Redactor.ForReading(path) + ". Restore the folder, or remove the project from T-Rex.", ToastKind.Error);
            return;
        }
        App.OpenProjectWindow(path);
    }

    public void ClearProject()
    {
        // A running request is parked, never refused: it keeps working in the background. Only a pending question keeps it in front.
        // The chat in front is waiting for an answer, so it stays in front and the question is never lost. The refusal names it, because a
        // row that only highlights while a toast goes unread reads as a broken list.
        if (IsRunning && !ParkRunning())
        {
            Ui?.Toast("Answer the question first", (Session?.Title is { Length: > 0 } waiting ? "\"" + waiting + "\" is" : "This chat is")
                + " waiting for your answer. Answer it, then open another conversation.", ToastKind.Info);
            return;
        }
        SaveState(); // Preserve this project's draft before returning to the projectless draft.
        ClearDraftFullAccess();
        // Full Access is granted for a folder, so clearing the folder ends this chat's grant: reopening the same folder later must not restore a switch
        // the person has already been told is off. A run parked in the background keeps the grant it captured when it started.
        RevokeChatGrant(Session?.Id);
        Project = null;
        var projectlessDraft = State.DraftAttachments.ToList();
        RestoreDraftAttachments([]);
        if (State.LastChatSessionId is { Length: > 0 } chat && Core.Sessions.Load(chat) is { Projectless: true } conversation) ShowSession(conversation);
        else ClearSession();
        // Same as a project switch: the projectless draft comes back after the chat is settled.
        RestoreDraftAttachments(projectlessDraft);
        LoadSkillOverrides();
        State.Project = "";
        Settings.LastProject = "";
        SaveState();
        SaveSettings();
        using (PerfDiagnostics.Time("ev.ProjectChanged")) ProjectChanged?.Invoke();
    }

    public void SaveProject(ProjectProfile profile)
    {
        Core.SettingsStore.SaveProject(profile);
        if (Project?.Path == profile.Path) Project = profile;
        using (PerfDiagnostics.Time("ev.ProjectChanged")) ProjectChanged?.Invoke();
    }

    public void SelectModel(string agentId, string model, string? providerId = null)
    {
        AgentOptions options;
        if (Project is { } project)
        {
            if (!project.AgentOptions.TryGetValue(agentId, out var selected))
            {
                var inherited = Settings.AgentOptions.GetValueOrDefault(agentId) ?? new AgentOptions();
                selected = new AgentOptions
                {
                    Model = inherited.Model, CustomModel = inherited.CustomModel, ProviderId = inherited.ProviderId,
                    Effort = inherited.Effort, Temperature = inherited.Temperature, ContextWindow = inherited.ContextWindow,
                    AllowWrites = inherited.AllowWrites,
                };
                project.AgentOptions[agentId] = selected;
            }
            options = selected;
            options.Model = model;
            options.CustomModel = model == "auto" || model.Length > 0 && Core.Models.Cached(agentId)?.Models.Any(item => item.Id == model) != true;
            if (providerId is not null) options.ProviderId = providerId;
            SaveProject(project);
        }
        else
        {
            options = Settings.AgentOptions.GetValueOrDefault(agentId) ?? new AgentOptions();
            options.Model = model;
            options.CustomModel = model == "auto" || model.Length > 0 && Core.Models.Cached(agentId)?.Models.Any(item => item.Id == model) != true;
            if (providerId is not null) options.ProviderId = providerId;
            Settings.AgentOptions[agentId] = options;
            SaveSettings();
        }
    }

    public void SaveSettings()
    {
        InvalidateMembers();
        PerfDiagnostics.Mark("save.settings");
        try { Core.SaveSettings(Core.Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ReportPersistenceFailure(ex);
            Ui?.Toast("Settings could not be saved", Redactor.Redact(ex.Message), ToastKind.Error);
        }
        using (PerfDiagnostics.Time("ev.SettingsChanged")) SettingsChanged?.Invoke();
    }

    private void ReportPersistenceFailure(Exception error)
    {
        Core.Log.Error("workspace_save_failed", error);
        if (Session is { } session) session.PersistenceWarning = "Workspace state could not be saved. Keep this window open and check free storage and folder access.";
    }

    public bool RetrySessionSave()
    {
        if (Session is not { } session) return false;
        var saved = Core.Sessions.Save(session);
        if (saved) { SaveSettings(); SaveState(); }
        using (PerfDiagnostics.Time("ev.SessionChanged")) SessionChanged?.Invoke();
        return saved && session.PersistenceWarning.Length == 0;
    }

    // ------------------------------------------------------------ discovery

    private long _scanRaisedAt;
    private bool _scanRaisePending;
    /// <summary>Raises at most one scan update per <see cref="ScanProgressInterval"/>; the last update is never lost.</summary>
    internal static readonly TimeSpan ScanProgressInterval = TimeSpan.FromMilliseconds(250);
    internal int ScanProgressRaises { get; private set; }

    /// <summary>
    /// A full scan reports every discovered tool (hundreds). Each ScanChanged redraws agent cards, status orbs and the
    /// welcome view on the UI thread, so per-item raises froze the window for seconds. Progress is coalesced here.
    /// </summary>
    private void RaiseScanProgress()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) { Avalonia.Threading.Dispatcher.UIThread.Post(RaiseScanProgress); return; }
        var now = Environment.TickCount64;
        if (now - _scanRaisedAt >= ScanProgressInterval.TotalMilliseconds && !_scanRaisePending)
        {
            RaiseScanNow();
            return;
        }
        if (_scanRaisePending) return;
        _scanRaisePending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            _scanRaisePending = false;
            RaiseScanNow();
        }, ScanProgressInterval);
    }

    /// <summary>The interval counts from the end of the redraw, so a redraw slower than the interval cannot keep the window busy for the whole scan.</summary>
    private void RaiseScanNow()
    {
        ScanProgressRaises++;
        using (PerfDiagnostics.Time("scan.progress.handlers")) ScanChanged?.Invoke();
        _scanRaisedAt = Environment.TickCount64;
    }

    /// <summary>Background scan: quick file check first, then health checks item by item.</summary>
    public async Task ScanAsync()
    {
        if (Scanning) return;
        Scanning = true;
        ScanChanged?.Invoke();
        try
        {
            Scan = await Task.Run(() => Core.Discovery.QuickScan());
            using (PerfDiagnostics.Time("scan.quick.handlers")) ScanChanged?.Invoke();
            var progress = new Progress<DiscoveredItem>(item =>
            {
                if (Scan is null) return;
                var items = Scan.Items.ToList();
                var index = items.FindIndex(existing => existing.Id == item.Id);
                if (index >= 0) items[index] = item; else items.Add(item);
                Scan = Scan with { Items = items };
                RaiseScanProgress();
            });
            Scan = await Task.Run(() => Core.Discovery.FullScanAsync(progress, CancellationToken.None));
        }
        catch (Exception ex)
        {
            Core.Log.Error("scan_failed", ex);
            Ui?.Toast("Scan failed", ex.Message, ToastKind.Error);
        }
        finally
        {
            Scanning = false;
            using (PerfDiagnostics.Time("scan.done.handlers")) ScanChanged?.Invoke();
        }
        // Sign-in and model checks for installed agents (quota-free; cached model lists are reused).
        var installed = Scan?.Items.Where(item => item.HasAdapter && item.Status is AgentStatus.Supported or AgentStatus.Available or AgentStatus.AuthRequired).Select(item => item.Id).ToList() ?? [];
        // An agent that was found on an earlier launch but is not found yet (PATH still starting up after login) is looked for again a few times.
        foreach (var attempt in Enumerable.Range(0, 3))
        {
            // Detection scans PATH and reads version files: never on the UI thread.
            var known = installed.ToArray();
            var missing = await Task.Run(() => Core.Registry.Adapters.Select(adapter => adapter.Id).Where(id => !known.Contains(id, StringComparer.OrdinalIgnoreCase) && Core.Registry.PersistedPath?.Invoke(id) is { Length: > 0 })
                .Where(id => Core.Registry.Detect(id).Status is not (AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported)).ToList());
            installed.AddRange(missing);
            if (missing.Count > 0 || attempt == 2) break;
            if (!Core.Registry.Adapters.Any(adapter => Core.Registry.PersistedPath?.Invoke(adapter.Id) is { Length: > 0 } && !installed.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase))) break;
            await Task.Delay(2000);
        }
        _ = CheckAgentUpdatesAsync(installed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        await Task.WhenAll(installed.Select(id => CheckAgentAsync(id, false)));
        await RefreshConnectionAuthAsync(force: true);
    }

    /// <summary>Refreshes sign-in after startup and when T-Rex regains focus from a browser or terminal.</summary>
    public async Task RefreshConnectionAuthAsync(bool force = false)
    {
        // Coming back to the window while something still needs a sign-in checks soon (that is where the person just was). When everything
        // was fine last time, starting 'gh' and calling every service again on each window switch only costs time.
        var quiet = _connectionAuthNeedsAttention ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(10);
        if (_checkingConnectionAuth || !force && DateTimeOffset.UtcNow - _lastConnectionAuthCheck < quiet) return;
        _checkingConnectionAuth = true;
        try
        {
            // Window activation runs this on the UI thread: the executable search and the installed-skill scan read the disk, so they run off it.
            var (hasGh, cliConnections, keyConnections) = await Task.Run(() => (
                Core.Platform.FindExecutable("gh") is not null,
                Core.Skills.Installed().Where(skill => skill.Enabled && skill.Manifest.Auth?.Type == SkillAuthType.CliLogin).ToList(),
                Core.Skills.Installed().Where(skill => skill.Enabled && skill.Manifest.Kind != SkillKind.Mcp && skill.Manifest.Auth is { Type: SkillAuthType.ApiKey, Test: not null } && Core.Skills.HasAccountKey(skill.Id, skill.Manifest)).ToList()));
            var attention = 0;
            if (hasGh) { await CheckGitHubCliAsync(); if (GhSignedIn == false) attention = 1; }
            await Task.WhenAll(cliConnections.Select(async skill =>
            {
                try { await Core.CliConnections.VerifyAsync(skill.Manifest, CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Core.Log.Error("cli_connection_check_failed", ex, new { skill = skill.Id }); }
            }));
            await Task.WhenAll(keyConnections.Select(async skill =>
            {
                var (ok, message) = await Core.Skills.TestConnectionAsync(skill.Id, skill.Manifest, CancellationToken.None);
                if (!ok) Interlocked.Exchange(ref attention, 1);
                Core.ConnectionChecks.Record(new Trex.Core.Connections.ConnectionCheck
                {
                    SkillId = skill.Id, Agent = "trex", Ok = ok, ToolSeen = ok,
                    Configuration = "api-auth|" + skill.Id + "|" + skill.Manifest.Version, Message = message,
                });
            }));
            _connectionAuthNeedsAttention = attention == 1;
            ConnectionsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            Core.Log.Error("connection_auth_refresh_failed", ex);
        }
        finally { _checkingConnectionAuth = false; _lastConnectionAuthCheck = DateTimeOffset.UtcNow; }
    }

    // ------------------------------------------------ agent setup and models

    /// <summary>Last sign-in check per agent (never contains credentials).</summary>
    public Dictionary<string, AuthCheck> Auth { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Agents with an install, sign-in or model check in progress.</summary>
    public HashSet<string> AgentBusy { get; } = new(StringComparer.OrdinalIgnoreCase);

    public AgentReadiness Readiness(string id)
    {
        var status = Scan?.Items.FirstOrDefault(item => item.Id == id)?.Status ?? Core.Registry.LastDetection(id)?.Status ?? AgentStatus.Unknown;
        var auth = Auth.GetValueOrDefault(id);
        return DecideReadiness(status, auth, Core.Registry.Availability(id).State, Core.Registry.HasSuccessfulRun(id),
            () => Core.Models.Cached(id, "", Project?.Path)?.Status == ModelDiscoveryStatus.AuthenticationRequired);
    }

    /// <summary>
    /// Readiness from the last detection, the last sign-in check and the last run signal. A run that failed because the
    /// adapter is misconfigured shows the agent as not working until a later run or check succeeds.
    /// </summary>
    internal static AgentReadiness DecideReadiness(AgentStatus status, AuthCheck? auth, AgentAvailabilityState availability,
        bool hasSuccessfulRun, Func<bool> catalogNeedsSignIn)
    {
        if (status is AgentStatus.Available or AgentStatus.Supported
            && auth?.State != AuthState.SignedIn
            && (availability == AgentAvailabilityState.AuthenticationRequired || catalogNeedsSignIn()))
            return AgentReadiness.InstalledAuthRequired;
        if (status is AgentStatus.Available or AgentStatus.Supported && availability == AgentAvailabilityState.AdapterConfigurationError)
            return AgentReadiness.InstalledBroken;
        if (status is not (AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported or AgentStatus.AuthRequired or AgentStatus.Broken)
            && auth?.State is not (AuthState.SignedOut or AuthState.Unusable)
            && hasSuccessfulRun) return AgentReadiness.InstalledReady;
        return AgentReadinessText.From(status, auth);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string Problem)> _routeProblems = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _routeChecks = new();
    internal static readonly TimeSpan RouteProblemLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// UI-safe route check for agent cards. The full check can open a TCP connection to a custom OpenCode endpoint
    /// (up to 1.2 s), so it runs on a worker thread; the card shows the last known answer and <paramref name="ready"/>
    /// redraws it once a new answer arrives. At most one check runs per agent, model and project.
    /// </summary>
    internal string ModelRouteProblemCached(TeamMember member, string? projectPath, Action ready)
    {
        if (member.ModelConfigurationProblem.Length > 0) return member.ModelConfigurationProblem;
        if (member.Adapter is not OpenCodeAdapter || member.Model is not { Length: > 0 }) return "";
        var key = member.Id + "|" + member.Model + "|" + projectPath;
        var known = _routeProblems.TryGetValue(key, out var cached) ? cached : ((DateTimeOffset At, string Problem)?)null;
        if ((known is null || DateTimeOffset.UtcNow - known.Value.At > RouteProblemLifetime) && _routeChecks.TryAdd(key, 0))
            _ = Task.Run(async () =>
            {
                try
                {
                    var problem = await ModelRouteProblemAsync(member, projectPath, CancellationToken.None).ConfigureAwait(false);
                    var changed = known?.Problem != problem;
                    _routeProblems[key] = (DateTimeOffset.UtcNow, problem);
                    if (changed) Avalonia.Threading.Dispatcher.UIThread.Post(ready);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                finally { _routeChecks.TryRemove(key, out _); }
            });
        return known?.Problem ?? "";
    }

    internal async Task<string> ModelRouteProblemAsync(TeamMember member, string? projectPath, CancellationToken cancellationToken)
    {
        if (member.ModelConfigurationProblem.Length > 0) return member.ModelConfigurationProblem;
        if (member.Adapter is not OpenCodeAdapter || member.Model is not { Length: > 0 } model) return "";
        if (Session is { } session && projectPath is not null && SessionStore.SamePath(session.Project, projectPath)
            && session.Runs.LastOrDefault(run => run.AgentId == member.Id && run.Model == model)?.ProviderFailureCode == "provider.no-route")
            return $"OpenCode rejected {model} with provider.no-route. Choose a listed model or verify read access before building.";
        if (await OpenCodeAdapter.EndpointProblemAsync(model, OpenCodeAdapter.ConfigFiles(projectPath), cancellationToken).ConfigureAwait(false) is { Length: > 0 } endpointProblem)
            return endpointProblem;
        var discovery = Core.Models.Cached(member.Id, "", projectPath);
        return discovery?.Status is ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty
            && !Core.Models.IsStale(member.Id, "", projectPath)
            && ModelSelection.Find(discovery.Models, model) is null
            ? $"OpenCode no longer offers {model}, the model you chose. Choose another model; T-Rex does not switch models for you."
            : "";
    }

    /// <summary>Code editors found on this computer that T-Rex can launch.</summary>
    internal IReadOnlyList<DiscoveredItem> Editors() => Scan?.Ides
        .Where(item => item.Location.Length > 0 && Trex.Core.Agents.Editors.IsEditor(item.Id)
            && Trex.Core.Agents.Editors.Launchable(Core.Platform.Os, item.Location) is not null).ToList() ?? [];

    private ExecutionLedger? _ledger;
    private ExecutionLedger Ledger => _ledger ??= new ExecutionLedger(Path.Combine(Core.Platform.Paths.DataRoot, "execution-evidence.json"));

    /// <summary>
    /// Verified execution for this agent, provider and model. Evidence from the current session is
    /// recorded in a persistent ledger so it survives new sessions, model refreshes and restarts.
    /// </summary>
    internal (bool Read, bool Write) ExecutionEvidence(TeamMember member)
    {
        var provider = member.Provider?.Name ?? member.Adapter.Provider;
        var stored = Ledger.Get(member.Id, provider, member.Model);
        var live = SessionEvidence(member);
        if (live.Read || live.Write) Ledger.Record(member.Id, provider, member.Model, live.Read, live.Write);
        return (stored.Read || live.Read, stored.Write || live.Write);
    }

    private (bool Read, bool Write) SessionEvidence(TeamMember member)
    {
        if (Project is not { } project || Session is not { } session
            || !SessionStore.SamePath(project.Path, session.Project)) return (false, false);
        var runs = session.Runs.Where(run => run.AgentId == member.Id && run.Outcome == nameof(RunOutcome.Ok)
            && member.Model is { } model && run.Model == model && run.RunId.Length > 0
            && run.Provider == (member.Provider?.Name ?? member.Adapter.Provider)).ToArray();
        var read = RuntimeEvents.Snapshot(session).Any(evt => evt.Kind == RuntimeEventKind.FileRead
            && (evt.Source == RuntimeEventSource.Provider
                || evt.Source == RuntimeEventSource.Trex && evt.NativeType is "list_entries" or "inspect_file" or "read_text" or "search_files" or "read_chunk" or "hash_file")
            && evt.State.Equals("Completed", StringComparison.OrdinalIgnoreCase)
            && runs.Any(run => run.RunId == evt.RunId));
        var write = session.Changes.Count > 0 && runs.Any(run => run.TaskId.Length > 0
            && session.Tasks.Any(task => task.Id == run.TaskId && task.NeedsWrite && task.State == TaskState.Done)
            && session.Artifacts.Any(artifact => artifact.TaskId == run.TaskId && artifact.Kind == ArtifactKind.File
                && session.Changes.Any(change => !change.Kind.Equals("deleted", StringComparison.OrdinalIgnoreCase)
                    && SessionStore.SamePath(Path.Combine(project.Path, artifact.Path), Path.Combine(project.Path, change.Path)))));
        return (read, write);
    }

    /// <summary>
    /// Checks sign-in and, when the agent can be used, refreshes its model list if
    /// the cached one expired. Checks that could start a sign-in by themselves run
    /// only when the user asked (<paramref name="userInitiated"/>) or the agent was signed in before.
    /// </summary>
    public async Task CheckAgentAsync(string id, bool userInitiated)
    {
        if (Core.Registry.Get(id) is not { } adapter || !AgentBusy.Add(adapter.Id)) return;
        RaiseScanProgress();
        try
        {
            // Detection probes PATH and version files, and the first catalog read parses a large JSON file:
            // both run on a worker thread so startup checks of several agents never block the window.
            var detection = await Task.Run(() => Core.Registry.DetectionForRun(adapter.Id));
            if (detection.Status is AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported) { Auth.Remove(adapter.Id); return; }
            if (!userInitiated && !adapter.PassiveAuthCheck && Core.Registry.HasSuccessfulRun(id)) return;
            var signedIn = Auth.GetValueOrDefault(adapter.Id)?.State == AuthState.SignedIn;
            var known = signedIn || Core.WasVerified(adapter.Id) || await Task.Run(() => Core.Models.Cached(adapter.Id)?.Status == ModelDiscoveryStatus.Ok);
            if (!adapter.PassiveAuthCheck && !userInitiated && !known) return;
            if (adapter is AntigravityAdapter)
            {
                // The native catalog is also the account check. Reuse that response instead of launching agy twice.
                var catalog = await RefreshModelsCoreAsync(adapter, userInitiated, providerId: "", maxAge: ModelCatalog.StartAge);
                if (!catalog.IsCached && (catalog.Status == ModelDiscoveryStatus.Ok
                    || userInitiated && catalog.Status == ModelDiscoveryStatus.AuthenticationRequired))
                    Core.Registry.ResetHealth(adapter.Id);
                if (catalog.Status == ModelDiscoveryStatus.Ok) Core.MarkVerified(adapter.Id);
                return;
            }
            var before = Auth.GetValueOrDefault(adapter.Id)?.State;
            var auth = await Task.Run(() => adapter.CheckAuthAsync(detection, CancellationToken.None));
            Auth[adapter.Id] = auth;
            if (auth.State == AuthState.SignedIn || userInitiated && auth.State == AuthState.SignedOut)
                Core.Registry.ResetHealth(adapter.Id);
            // A new sign-in (or a different account) can change the model list: refresh it now rather than waiting for the cache to expire.
            var signedInNow = auth.State == AuthState.SignedIn && before is not null && before != AuthState.SignedIn;
            var stale = !userInitiated && !signedInNow && await Task.Run(() => Core.Models.IsStale(adapter.Id, maxAge: ModelCatalog.StartAge));
            if (auth.State is AuthState.SignedIn or AuthState.NotRequired or AuthState.Unknown && (userInitiated || signedInNow || stale))
                await RefreshModelsCoreAsync(adapter, userInitiated || signedInNow, maxAge: ModelCatalog.StartAge);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Log.Error("agent_check_failed", ex, new { agent = adapter.Id });
        }
        finally
        {
            AgentBusy.Remove(adapter.Id);
            RaiseScanProgress();
        }
    }

    /// <summary>Account usage per agent, as the agents reported it (memory only).</summary>
    /// <remarks>
    /// A reader gets one complete snapshot, so a refresh that lands mid-render can never change the map under an enumeration.
    /// A refresh replaces the published dictionary instead of writing into it.
    /// </remarks>
    public IReadOnlyDictionary<string, AccountUsage> AccountUsage
    {
        get { lock (_accountUsageGate) return _accountUsage; }
    }
    private readonly object _accountUsageGate = new();
    private Dictionary<string, AccountUsage> _accountUsage = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Publishes a new usage snapshot atomically; a dictionary a reader already holds is never written again.</summary>
    internal void SetAccountUsage(string id, AccountUsage usage)
    {
        lock (_accountUsageGate)
            _accountUsage = new Dictionary<string, AccountUsage>(_accountUsage, StringComparer.OrdinalIgnoreCase) { [id] = usage };
    }

    public async Task RefreshAccountUsageAsync(string id)
    {
        if (Core.Registry.Get(id) is not IAccountUsageSource source) return;
        var detection = Core.Registry.DetectionForRun(id);
        try
        {
            var usage = await source.GetAccountUsageAsync(detection, CancellationToken.None);
            SetAccountUsage(id, usage);
            Core.Ledger.SetQuota(id, usage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Core.Log.Error("account_usage_failed", ex, new { agent = id });
            SetAccountUsage(id, Trex.Core.Agents.AccountUsage.NotReported("Could not read usage: " + Trex.Core.Runtime.Redactor.Redact(ex.Message)));
        }
    }

    internal AgentOptions ModelOptions(string id, ProjectProfile? project) =>
        project?.AgentOptions.GetValueOrDefault(id) ?? Settings.AgentOptions.GetValueOrDefault(id) ?? new();

    internal string ModelProviderId(string id, AgentOptions options) =>
        Core.Registry.Get(id) is ProviderAdapter && options.ProviderId.Length == 0
            ? Settings.Providers.FirstOrDefault()?.Id ?? "" : options.ProviderId;

    internal void SaveModelOptions(ProjectProfile? project, IReadOnlyDictionary<string, AgentOptions> changes)
    {
        InvalidateMembers();
        var destination = project?.AgentOptions ?? Settings.AgentOptions;
        foreach (var (id, options) in changes) destination[id] = options;
        if (project is not null) Core.SettingsStore.SaveProject(project);
        SaveSettings();
        RaiseScanProgress();
    }

    /// <summary>The person's own "Refresh models": always asks the agent again, for the list every project shares and for the open project's own one.</summary>
    public Task<ModelDiscovery?> RefreshModelsAsync(string id)
    {
        var provider = ModelProviderId(id, ModelOptions(id, Project));
        var shared = RefreshModelsAsync(id, provider, true, null);
        // A second press joins the refresh that is running.
        return ModelCatalog.NativeProject(id, Project?.Path) is { } own ? BothAsync(shared, RefreshModelsAsync(id, provider, true, own)) : shared;

        static async Task<ModelDiscovery?> BothAsync(Task<ModelDiscovery?> shared, Task<ModelDiscovery?> project)
        {
            await Task.WhenAll(shared, project);
            return await project;
        }
    }

    public Task<ModelDiscovery?> RefreshModelsAsync(string id, string providerId, bool force = true, string? projectPath = null, TimeSpan? maxAge = null)
    {
        if (Core.Registry.Get(id) is not { } adapter) return Task.FromResult<ModelDiscovery?>(null);
        var key = ModelRefreshKey(adapter.Id, providerId, projectPath);
        lock (_modelRefreshLock)
        {
            // A background look may decide the list is new enough and ask nothing; a person who pressed Refresh is never given that answer.
            if (_modelRefreshes.TryGetValue(key, out var pending) && (pending.Force || !force)) return pending.Task;
            var cancellation = new CancellationTokenSource();
            var task = RefreshModelsSingleFlightAsync(adapter, key, providerId, projectPath, force, maxAge, cancellation);
            _modelRefreshes[key] = new(task, cancellation, force);
            return task;
        }
    }

    private static string ModelRefreshKey(string id, string providerId, string? projectPath) =>
        id + "|" + providerId + (id == "opencode" ? "|" + ModelCatalog.NativeProject(id, projectPath) : "");

    public bool IsRefreshingModels(string id, string? providerId = null, string? projectPath = null)
    {
        var key = ModelRefreshKey(id, providerId ?? ModelProviderId(id, ModelOptions(id, Project)), providerId is null ? Project?.Path : projectPath);
        lock (_modelRefreshLock) return _modelRefreshes.TryGetValue(key, out var operation) && !operation.Task.IsCompleted;
    }

    public void CancelModelRefresh(string id, string? providerId = null, string? projectPath = null)
    {
        CancellationTokenSource? cancellation;
        var key = ModelRefreshKey(id, providerId ?? ModelProviderId(id, ModelOptions(id, Project)), providerId is null ? Project?.Path : projectPath);
        lock (_modelRefreshLock) cancellation = _modelRefreshes.GetValueOrDefault(key)?.Cancellation;
        try { cancellation?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task<ModelDiscovery?> RefreshModelsSingleFlightAsync(IAgentAdapter adapter, string key, string providerId,
        string? projectPath, bool force, TimeSpan? maxAge, CancellationTokenSource cancellation)
    {
        await Task.Yield();
        AgentBusy.Add(adapter.Id);
        RaiseScanProgress();
        try { return await RefreshModelsCoreAsync(adapter, force, cancellation.Token, providerId, projectPath, maxAge); }
        finally
        {
            AgentBusy.Remove(adapter.Id);
            lock (_modelRefreshLock)
            {
                if (_modelRefreshes.TryGetValue(key, out var current) && ReferenceEquals(current.Cancellation, cancellation))
                    _modelRefreshes.Remove(key);
            }
            cancellation.Dispose();
            RaiseScanProgress();
        }
    }

    private async Task<ModelDiscovery> RefreshModelsCoreAsync(IAgentAdapter adapter, bool force, CancellationToken cancellationToken = default,
        string? providerId = null, string? projectPath = null, TimeSpan? maxAge = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // OpenCode downloads its catalog after it starts, which a slow computer or connection needs time for; the list on screen stays usable.
        var seconds = adapter is OpenCodeAdapter ? 75 : 30;
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        Task<ModelDiscovery>? refresh = null;
        try
        {
            var refreshToken = timeout.Token;
            refresh = Task.Run(() => Core.Models.RefreshAsync(adapter.Id, force, refreshToken, providerId, projectPath, maxAge), refreshToken);
            var result = await refresh.WaitAsync(timeout.Token);
            TellMissingModel(adapter, providerId, result);
            if (adapter is AntigravityAdapter && !result.IsCached)
                Auth[adapter.Id] = result.Status switch
                {
                    ModelDiscoveryStatus.Ok => new(AuthState.SignedIn),
                    ModelDiscoveryStatus.AuthenticationRequired => new(AuthState.SignedOut, result.Message),
                    _ => new(AuthState.Unknown, result.Message),
                };
            return result;
        }
        catch (OperationCanceledException)
        {
            if (refresh is not null) _ = ObserveLateModelRefreshAsync(refresh);
            var message = cancellationToken.IsCancellationRequested
                ? $"Refreshing {adapter.Name}'s model list was cancelled. Select Refresh models to try again."
                : $"Refreshing {adapter.Name}'s model list timed out after {seconds} seconds. Check that the agent is running and signed in, then try again.";
            return Core.Models.RecordFailure(adapter.Id, message, providerId, projectPath);
        }
        catch (Exception ex)
        {
            Core.Log.Error("model_refresh_failed", ex, new { agent = adapter.Id });
            var message = "Could not refresh " + adapter.Name + "'s models: " + Trex.Core.Runtime.Redactor.Redact(ex.Message);
            return Core.Models.RecordFailure(adapter.Id, message, providerId, projectPath);
        }
    }

    private static async Task ObserveLateModelRefreshAsync(Task<ModelDiscovery> refresh)
    {
        try { await refresh.ConfigureAwait(false); }
        catch (Exception) { /* The UI already received the bounded timeout/cancellation result. */ }
    }

    private sealed record ModelRefreshOperation(Task<ModelDiscovery?> Task, CancellationTokenSource Cancellation, bool Force);

    /// <summary>Opens the agent's own sign-in in a visible, interactive terminal (so its messages can be read and a code pasted back), then refreshes the status when the command ends or the sign-in is detected.</summary>
    public async Task<bool> StartSignInAsync(string id)
    {
        if (Core.Registry.Get(id) is not { } adapter || adapter.Setup.LoginArguments is not { } arguments) return false;
        var detection = Core.Registry.DetectionForRun(adapter.Id);
        if (detection.Path is null) return false;
        var folder = Project?.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // One click: agents with a browser sign-in command sign in in the background; the terminal is only the fallback.
        if (Trex.Core.Agents.OneClickSignIn.BackgroundArguments(adapter.Id) is { } background)
        {
            Core.Log.Write("agent_sign_in_started", new { agent = adapter.Id, mode = "background" });
            Ui?.Toast("Signing in", $"Finish signing in to {adapter.Name} in your browser. T-Rex detects it automatically.", ToastKind.Info);
            var outcome = await Trex.Core.Agents.OneClickSignIn.RunAsync(Core.Runner, detection.Path, background, Core.Platform.Paths.DataRoot,
                page => Avalonia.Threading.Dispatcher.UIThread.Post(() => Core.Platform.OpenUrl(page)),
                async token => (await adapter.CheckAuthAsync(detection, token)).State == AuthState.SignedIn,
                TimeSpan.FromMinutes(5), CancellationToken.None, (adapter as Trex.Core.Agents.CliAgentAdapter)?.AgentEnvironment());
            Core.Log.Write("agent_sign_in_finished", new { agent = adapter.Id, outcome = outcome.Outcome.ToString() });
            if (outcome.Outcome == Trex.Core.Agents.SignInOutcome.SignedIn)
            {
                await AfterSignInCommandAsync(adapter, detection);
                return true;
            }
            if (outcome.Outcome != Trex.Core.Agents.SignInOutcome.NeedsTerminal)
            {
                Ui?.Toast("Sign-in did not finish", outcome.Detail.Length > 0 ? outcome.Detail : "Try again, or sign in from a terminal.", ToastKind.Error);
                return false;
            }
        }
        if (!(Ui?.RunInPanelTerminal(detection.Path, arguments, folder, () => _ = AfterSignInCommandAsync(adapter, detection)) ?? false) && !Core.Platform.RunInTerminal(detection.Path, arguments, folder))
        {
            Ui?.Toast("Could not open a terminal", $"Open a terminal yourself and run: {Path.GetFileNameWithoutExtension(detection.Path)} {string.Join(' ', arguments)}", ToastKind.Error);
            return false;
        }
        Core.Log.Write("agent_sign_in_started", new { agent = adapter.Id });
        if (!adapter.PassiveAuthCheck) return true; // the user presses "Check sign-in" when done
        var watch = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        Interlocked.Exchange(ref _signInWatch, watch)?.Cancel();
        try
        {
            var auth = await WaitForSignInAsync(token => adapter.CheckAuthAsync(detection, token), TimeSpan.FromSeconds(5), 60, watch.Token);
            if (auth is null)
            {
                if (!watch.IsCancellationRequested)
                    Ui?.Toast("Sign-in was not detected", $"{adapter.Name} did not report a signed-in account after 5 minutes. Finish signing in in the terminal, then press Check sign-in.", ToastKind.Error);
                return false;
            }
            Auth[adapter.Id] = auth;
            Core.Registry.ResetHealth(adapter.Id);
            Ui?.Toast("Signed in", $"{adapter.Name} account ready.", ToastKind.Success);
            await ScanAsync();
            await CheckAgentAsync(adapter.Id, true);
            return true;
        }
        finally
        {
            Interlocked.CompareExchange(ref _signInWatch, null, watch);
            watch.Dispose();
        }
    }

    /// <summary>
    /// Waits for a passive sign-in to be detected by the agent's own check. Returns the signed-in check, or null when the
    /// attempts run out or the wait is cancelled. Exhausting the attempts is a failure the caller reports, never a success.
    /// </summary>
    internal static async Task<AuthCheck?> WaitForSignInAsync(Func<CancellationToken, Task<AuthCheck>> check, TimeSpan interval, int attempts, CancellationToken token)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try { await Task.Delay(interval, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
            if (token.IsCancellationRequested) return null;
            try
            {
                var auth = await check(token).ConfigureAwait(false);
                if (auth.State == AuthState.SignedIn) return auth;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* the next attempt is the retry */ }
        }
        return null;
    }

    /// <summary>Stops waiting for a passive sign-in to be detected (the user cancelled or started another sign-in).</summary>
    public void CancelSignInWatch() => _signInWatch?.Cancel();

    /// <summary>The login command in the terminal ended: look at the account once and, when it is signed in, show Ready.</summary>
    private async Task AfterSignInCommandAsync(IAgentAdapter adapter, AgentDetection detection)
    {
        try
        {
            var auth = await adapter.CheckAuthAsync(detection, CancellationToken.None);
            if (auth.State != AuthState.SignedIn) return;
            Auth[adapter.Id] = auth;
            Core.Registry.ResetHealth(adapter.Id);
            Ui?.Toast("Signed in", $"{adapter.Name} account ready.", ToastKind.Success);
            await ScanAsync();
            await CheckAgentAsync(adapter.Id, true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Core.Log.Error("agent_sign_in_check_failed", ex); }
    }

    public async Task<bool> InstallAgentAsync(string id)
    {
        if (Core.Registry.Get(id) is not { } adapter || !AgentBusy.Add(adapter.Id)) return false;
        RaiseScanProgress();
        try
        {
            var (success, message) = await Core.Installer.InstallAsync(adapter, CancellationToken.None);
            Ui?.Toast(success ? $"{adapter.Name} installed" : $"{adapter.Name} was not installed", success ? "Next: sign in." : message, success ? ToastKind.Success : ToastKind.Error);
            return success;
        }
        finally
        {
            AgentBusy.Remove(adapter.Id);
            RaiseScanProgress();
            await ScanAsync();
        }
    }

    /// <summary>Runs the agent's own update command, then looks at the agent and its models again.</summary>
    public async Task<bool> UpdateAgentAsync(string id)
    {
        if (Core.Registry.Get(id) is not { } adapter || !AgentBusy.Add(adapter.Id)) return false;
        RaiseScanProgress();
        var success = false;
        try
        {
            // Spino keeps agents running between requests, and Windows does not replace a program that is running.
            await Trex.Core.Spino.SpinoBrains.ReleaseAsync();
            (success, var message) = await Core.AgentUpdates.UpdateAsync(adapter, Core.Registry.DetectionForRun(adapter.Id), CancellationToken.None);
            Ui?.Toast(success ? $"{adapter.Name} updated" : $"{adapter.Name} was not updated", success ? "T-Rex is reading its models again." : message, success ? ToastKind.Success : ToastKind.Error);
            return success;
        }
        finally
        {
            AgentBusy.Remove(adapter.Id);
            RaiseScanProgress();
            await ScanAsync();
            if (success) await RefreshModelsAsync(adapter.Id);
        }
    }

    /// <summary>Whether the installed agents are old, asked quietly after a scan. Only a package name leaves this computer.</summary>
    private async Task CheckAgentUpdatesAsync(IReadOnlyList<string> installed)
    {
        if (!Settings.CheckForUpdates || !Settings.Permissions.Network) return;
        try
        {
            await Task.WhenAll(installed.Select(id => Task.Run(async () =>
            {
                if (Core.Registry.Get(id) is { } adapter)
                    await Core.AgentUpdates.CheckAsync(adapter, Core.Registry.DetectionForRun(id), CancellationToken.None);
            })));
        }
        catch (Exception ex) { Core.Log.Error("agent_update_check_failed", ex); }
        RaiseScanProgress();
    }

    private readonly Dictionary<string, (long At, IReadOnlyList<TeamMember> Members)> _membersCache = new(StringComparer.Ordinal);
    internal static readonly TimeSpan MembersLifetime = TimeSpan.FromSeconds(2);
    private readonly HashSet<string> _membersRebuilding = new(StringComparer.Ordinal);
    internal int MembersBuilt { get; private set; }

    /// <summary>
    /// The team as it would run now. Building it reads settings, model catalogs and provider state (measured ~55 ms),
    /// and Home, Activity and the pickers asked for it 10-15 times a second. UI-thread callers share one result until
    /// settings, project, discovery or models change, or two seconds pass.
    /// </summary>
    public IReadOnlyList<TeamMember> Members(string? teamId = null)
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return Core.BuildMembers(Project, teamId, null, ChatModels.ToDictionary(pair => pair.Key, pair => pair.Value));
        var key = (teamId ?? "") + "|" + (Project?.Path ?? "") + "|" + string.Join(",", ChatModels.OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value));
        var now = Environment.TickCount64;
        if (_membersCache.TryGetValue(key, out var cached))
        {
            if (now - cached.At < MembersLifetime.TotalMilliseconds) return cached.Members;
            // Stale-while-revalidate: the UI thread never waits for the rebuild (it reads settings, model catalogs and provider state,
            // about 55 ms). It gets the last team at once and the next call sees the fresh one.
            if (_membersRebuilding.Add(key))
            {
                var project = Project; var teamForBuild = teamId; var chatModels = ChatModels.ToDictionary(pair => pair.Key, pair => pair.Value);
                _ = Task.Run(() => Core.BuildMembers(project, teamForBuild, null, chatModels)).ContinueWith(task =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        _membersRebuilding.Remove(key);
                        if (task.IsCompletedSuccessfully && _membersCache.ContainsKey(key)) { _membersCache[key] = (Environment.TickCount64, task.Result); MembersBuilt++; }
                    }), TaskScheduler.Default);
            }
            return cached.Members;
        }
        using var timing = PerfDiagnostics.Time("workspace.members");
        var members = Core.BuildMembers(Project, teamId, null, ChatModels);
        MembersBuilt++;
        _membersCache[key] = (now, members);
        return members;
    }

    /// <summary>Drops the shared team so the next caller sees new settings, models or discovery results.</summary>
    internal void InvalidateMembers()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) _membersCache.Clear();
        else Avalonia.Threading.Dispatcher.UIThread.Post(_membersCache.Clear);
    }

    /// <summary>Explicit agent browser/terminal events, delivered on the UI thread.</summary>
    public event Action<string, AgentActivity>? AgentActivityReceived;
    public event Action? RuntimeChanged;
    public event Action? RuntimeSelectionChanged;
    public string SelectedRuntimeEventId { get; private set; } = "";
    public void SelectRuntimeEvent(string id) { SelectedRuntimeEventId = id; RuntimeSelectionChanged?.Invoke(); }

    // ------------------------------------------------------------- requests

    /// <summary>Starts a request. Returns false (with a message) when it cannot start.</summary>
    public async Task<bool> StartAsync(string request, string? teamId = null, IReadOnlyCollection<string>? agentIds = null, Session? continueFrom = null, Session? cloneOf = null, ChatMode? mode = null, bool resumeInterrupted = false)
    {
        if (IsRunning) { Ui?.Toast("A request is already running", "Wait for it to finish or cancel it first.", ToastKind.Info); return false; }
        if (string.IsNullOrWhiteSpace(request)) return false;
        var storageProblem = Trex.Core.Runtime.StorageCapacity.Check(Core.Platform.Paths.DataRoot, Project?.Path ?? Core.Platform.Paths.DataRoot);
        if (storageProblem.Length > 0) { Ui?.Toast("Storage needs attention", storageProblem, ToastKind.Error); return false; }
        var submittedAt = DateTimeOffset.UtcNow;
        var submissionStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        // A visible conversation continues across pages and retry actions. ClearSession is the explicit new-chat boundary.
        if (continueFrom is null && cloneOf is null && Session is { } shown &&
            (Project is null ? shown.Projectless : !shown.Projectless && Trex.Core.Sessions.SessionStore.SamePath(Project.Path, shown.Project)))
            continueFrom = shown;
        var chosenMode = mode ?? Mode;
        if (resumeInterrupted && (continueFrom is null || continueFrom.Status != SessionStatus.Interrupted && !RequestEngine.CanResumeToolBlocked(continueFrom) && !RequestEngine.CanResumePlan(continueFrom))) return false;
        var resumeSession = resumeInterrupted || continueFrom?.Question is not null ? continueFrom : null;
        if (new[] { continueFrom, cloneOf }.Where(item => item is not null).Cast<Session>()
            .Any(item => Project is null ? !item.Projectless : item.Projectless || !SessionStore.SamePath(item.Project, Project.Path)))
        {
            Ui?.Toast("Open the original project", "This conversation belongs to another project or workspace. Continue it in its original window; no request was started here.", ToastKind.Info);
            return false;
        }
        var recoverySources = new[] { continueFrom, cloneOf }.Where(item => item is not null).Cast<Session>()
            .Where(item => Project is null ? item.Projectless : !item.Projectless && SessionStore.SamePath(item.Project, Project.Path));
        var unresolvedWrites = recoverySources.Where(RequestEngine.RequiresWriteInspection).SelectMany(item => item.RecoveryCheckpoints).Where(item => item.BlocksWrites)
            .DistinctBy(item => item.Id).ToList();
        // An old uncertain write blocks only an exact replay and read-only discussion. A new, distinct request runs normally.
        var uncertainNote = "";
        if (unresolvedWrites.Count > 0 && !resumeInterrupted && IsFreshWriteRequest(request, chosenMode, Project?.Path))
        {
            uncertainNote = UncertainWriteNote(unresolvedWrites);
            unresolvedWrites = [];
            Ui?.Toast("Starting as a new task", "Earlier changes were not verified. The agent will check current files first. Nothing is replayed.", ToastKind.Info);
        }
        var inspectionOnly = unresolvedWrites.Count > 0;
        var projectless = Project is null;
        // One agent task per folder: a parked chat in this same folder is still working, so a second run here would edit the same files at the same time.
        if (!projectless && BackgroundRunInFolder(Project!.Path) is { } busy)
        {
            Ui?.Toast("Another chat is still working in this folder", "Your message is saved; press Send when that chat finishes.", ToastKind.Info);
            return false;
        }
        var classificationStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var intent = RequestClassifier.Classify(request, chosenMode, Project?.Path, PendingAttachments.Count > 0);
        if (PendingAttachments.Any(path => Trex.Core.Attachments.AttachmentService.Classify(path) == Trex.Core.Attachments.AttachmentKind.Image))
            intent = intent with { Needs = intent.Needs | NeededCapability.ImageInput, RequiresVisualInput = true };
        var classificationMs = System.Diagnostics.Stopwatch.GetElapsedTime(classificationStarted).TotalMilliseconds;
        if (inspectionOnly)
        {
            if (resumeInterrupted || RecoveryWriteRequested(request, chosenMode, Project?.Path))
                return SaveRecoveryMessage(request, continueFrom ?? cloneOf!, unresolvedWrites,
                    "Possible changes from the earlier task need review before retry. Your message is saved. You can inspect files, discuss results, or plan in this conversation.");
            resumeSession = null;
            chosenMode = ChatMode.Ask;
            intent = new RequestIntent(RequestKind.Question, Settings.Permissions.ReadFiles ? NeededCapability.ReadProject : NeededCapability.None, "Read-only recovery inspection.");
        }
        // Projectless build work uses a T-Rex-owned folder for this conversation.
        if (projectless && RequestClassifier.WithoutProject(intent) is null)
        {
            Ui?.Toast("Choose a project for this task", "This request needs existing project files or access outside the conversation workspace.", ToastKind.Info);
            return false;
        }
        if (Project is not null && !Directory.Exists(Project.Path)) { Ui?.Toast("Project folder unavailable", "Choose an existing project folder.", ToastKind.Info); return false; }
        if (Project is { AllowWrites: false } && intent.Kind == RequestKind.Build && intent.Has(NeededCapability.EditProject))
        {
            Ui?.Toast("This project is read-only", "Allow file changes to run this.", ToastKind.Info);
            return false;
        }
        if (projectless) intent = RequestClassifier.WithoutProject(intent)!;
        var workspacePath = projectless ? Trex.Core.Sessions.ConversationWorkspace.GetOrCreate(Core.Platform.Paths.DataRoot, continueFrom) : "";
        var profile = Project ?? ConversationToolProfile(workspacePath);
        var memberSelectionStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        agentIds ??= ChatAgents is { Count: > 0 } ? ChatAgents.ToArray() : null;
        var members = Core.BuildMembers(profile, teamId, agentIds, ChatModels);
        if (inspectionOnly)
        {
            members = members.Where(member => member.Adapter.CanEnforceReadOnly).ToList();
            if (members.Count == 0)
                return SaveRecoveryMessage(request, continueFrom ?? cloneOf!, unresolvedWrites,
                    "Your message is saved, not run: this chat recorded changes that were never checked, and no agent here can enforce read-only. "
                    + "Press \"I checked the files · clear this\" on this card, then send the message again. "
                    + Shorten(Redactor.Redact(unresolvedWrites.Last().Reason), 450)
                    + " Files and recorded changes remain available.");
        }
        // Job team: its rules go into every prompt; a read-only team never lets agents write, a local team uses local agents only.
        // Auto (the default) combines the teams this request needs; any other choice is used as picked.
        var autoTeamsStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var auto = Trex.Core.Teams.AutoTeams.Resolve(Settings, profile, request);
        var jobTeam = auto?.Team ?? Trex.Core.Teams.DepartmentCustomization.Resolve(Settings, profile);
        var autoTeamsMs = System.Diagnostics.Stopwatch.GetElapsedTime(autoTeamsStarted).TotalMilliseconds;
        if (auto is not null)
        {
            // The chosen teams are a line in the live work header, not a toast on every send.
            var catalog = Trex.Core.Teams.DepartmentCustomization.Catalog(Settings, profile);
            AutoTeamLabel = string.Join(", ", auto.Selection.TeamIds.Select(id => catalog.FirstOrDefault(team => team.Id == id)?.Name ?? id));
        }
        else AutoTeamLabel = "";
        if (jobTeam?.Approval == Trex.Core.Teams.ApprovalLevel.ReadOnly) members = members.Select(member => member with { CanWrite = false }).ToList();
        if (jobTeam?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst)
        {
            // An agent on Auto may use a local or a cloud model: pin it to the first local model it reported.
            members = members.Select(member => member.Privacy == Trex.Core.Agents.PrivacyKind.Mixed && member.Provider is null
                    && Core.Models.Cached(member.Id, "", profile.Path)?.Models.FirstOrDefault(model => model.Location == Trex.Core.Agents.PrivacyKind.Local) is { } local
                    ? member with { Model = local.Id, Effort = null, VisionModel = local.Vision, Privacy = Trex.Core.Agents.PrivacyKind.Local }
                    : member)
                .Where(member => member.Privacy == Trex.Core.Agents.PrivacyKind.Local).ToList();
        }
        // The same team rules apply when the person changes agents or models while this run is live.
        Func<IReadOnlyList<TeamMember>>? teamNow = inspectionOnly ? null : () =>
        {
            var next = Core.BuildMembers(profile, teamId, ChatAgents is { Count: > 0 } ? ChatAgents.ToArray() : null, ChatModels);
            if (jobTeam?.Approval == Trex.Core.Teams.ApprovalLevel.ReadOnly) next = next.Select(member => member with { CanWrite = false }).ToList();
            return jobTeam?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst ? next.Where(member => member.Privacy == Trex.Core.Agents.PrivacyKind.Local).ToList() : next;
        };
        if (members.Count == 0)
        {
            Ui?.Toast("No AI is connected yet", jobTeam?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst ? $"{jobTeam.Name} uses local models only. Start Ollama and turn it on in AI Team." : "Connect one to start.", ToastKind.Error);
            return false;
        }
        if (members.All(member => member.Privacy == PrivacyKind.Cloud) && !NetworkAvailable())
        {
            QueueComposerMessage(request, "network");
            return false;
        }
        if (!inspectionOnly && intent.Kind == RequestKind.Build && members.Count == 1
            && members[0].Adapter is OpenCodeAdapter
            && await ModelRouteProblemAsync(members[0], projectless ? null : profile.Path, CancellationToken.None) is { Length: > 0 } routeProblem)
        {
            Ui?.Toast("OpenCode model unavailable", routeProblem, ToastKind.Info);
            return false;
        }
        var memberSelectionMs = System.Diagnostics.Stopwatch.GetElapsedTime(memberSelectionStarted).TotalMilliseconds;

        // The host owns artifact writes; conversational adapters need no native write permission for those files.
        CapabilityPlan PlanFor() => CapabilityRouting.Plan(intent, Core.Router().Filter(members, Core.RoutingFor(profile)), Settings.Permissions, Core.ToolServers(), OperatingSystem.IsWindows(), hostOwnsFileWrites: false);
        var capabilityPlanStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var capabilities = PlanFor();
        var capabilityPlanMs = System.Diagnostics.Stopwatch.GetElapsedTime(capabilityPlanStarted).TotalMilliseconds;
        for (var attempt = 0; attempt < 4 && capabilities.Blocking.Any() && Ui is not null; attempt++)
        {
            var asked = new List<MissingCapability>();
            var fixedAny = false;
            foreach (var item in capabilities.Blocking.ToList())
            {
                // Full Access (or a trusted folder): the tool the request needs is turned on or installed without a question.
                if (Access.Allows(AccessEffect.CatalogInstalls) && item.Fix is RecoveryKind.TurnOnTool or RecoveryKind.InstallTool or RecoveryKind.OpenProductionTools && await FixAsync(item.Fix, item.Argument)) { fixedAny = true; continue; }
                asked.Add(item);
            }
            if (fixedAny) { capabilities = PlanFor(); continue; }
            if (asked.Count == 0) break;
            // One dialog for every missing permission. A request that needs read, commands and network used to open three dialogs in a row.
            if (asked.Count > 1 && asked.All(AskTogether))
            {
                var batch = await Ui.ResolveMissingBatchAsync(asked);
                if (batch == MissingBatchChoice.Cancel) return false;
                if (batch == MissingBatchChoice.Continue) break;
                if (batch == MissingBatchChoice.Allow)
                {
                    foreach (var item in asked) if (!await FixAsync(item.Fix, item.Argument)) return false;
                    if (asked.Any(item => item.Fix == RecoveryKind.AllowFileChanges) && jobTeam?.Approval != Trex.Core.Teams.ApprovalLevel.ReadOnly) members = Core.BuildMembers(profile, teamId, agentIds, ChatModels);
                    capabilities = PlanFor();
                    continue;
                }
            }
            var missing = asked[0];
            var choice = await Ui.ResolveMissingAsync(missing, capabilities.Missing);
            if (choice == MissingChoice.Cancel) return false;
            if (choice == MissingChoice.Continue) break;
            if (!await FixAsync(missing.Fix, missing.Argument)) return false;
            if (missing.Fix == RecoveryKind.AllowFileChanges && jobTeam?.Approval != Trex.Core.Teams.ApprovalLevel.ReadOnly) members = Core.BuildMembers(profile, teamId, agentIds, ChatModels);
            capabilities = PlanFor();
        }
        // Capability bridge: a production request works with any model, because T-Rex's local tools do the media. Missing runtimes become one-click fixes.
        if (!inspectionOnly && intent.Kind == RequestKind.Build && Trex.Core.Orchestration.CreativeProduction.IsProduction(request, jobTeam))
        {
            var platform = Core.Platform;
            var gaps = Trex.Core.Orchestration.CreativeProduction.Gaps(request,
                blender: Trex.Core.Connections.ProductionTools.FindDefinition("blender") is { } bl && Core.ProductionTools.Resolve(bl, profile, Settings.Permissions, members, Core.SafeMode, Settings.Approvals.AllowCommands).Installation.Executable is not null).ToList();
            // Full Access: a missing production tool (Blender) is installed now instead of stopping the request with "Tool missing".
            if (Access.Allows(AccessEffect.CatalogInstalls))
                foreach (var gap in gaps.Where(item => item.Fix == RecoveryKind.OpenProductionTools).ToList())
                    if (await FixAsync(gap.Fix, gap.Argument)) gaps.Remove(gap);
            capabilities = capabilities with { Missing = capabilities.Missing.Concat(gaps).ToList() };
            // Team · Auto: one checklist for everything worth installing (free and open-source tools), not one dialog per tool.
            // With Full Access the install runs without asking; otherwise nothing installs until the user ticks and confirms.
            if (auto is not null && Ui is not null && capabilities.Blocking.Where(item => item.Fix == RecoveryKind.InstallTool).ToList() is { Count: > 0 } wanted)
            {
                IReadOnlyList<string> approvedTools = wanted.Select(item => item.Argument).ToList();
                var handled = true;
                if (!Access.Allows(AccessEffect.CatalogInstalls))
                {
                    var answer = await Ui.ChecklistAsync("Install tools for better results?",
                        "T-Rex checked this computer. These free tools would improve the result. Tick what to install; T-Rex installs and configures them and then continues.",
                        wanted.Select(item => new ChecklistItem(item.Argument, item.Title, item.Detail)).ToList());
                    handled = answer.Handled;
                    if (answer.Handled && answer.Cancelled) return false;
                    if (answer.Handled) approvedTools = answer.Selected;
                }
                if (handled)
                {
                    foreach (var gap in wanted)
                    {
                        if (approvedTools.Contains(gap.Argument))
                        {
                            if (!await FixAsync(gap.Fix, gap.Argument)) return false;
                            capabilities = capabilities with { Missing = capabilities.Missing.Where(item => item != gap).ToList() };
                        }
                        else capabilities = capabilities with { Missing = capabilities.Missing.Select(item => item == gap ? item with { Blocking = false } : item).ToList() };
                    }
                }
            }
            for (var attempt = 0; attempt < 3 && capabilities.Blocking.FirstOrDefault(item => item.Fix == RecoveryKind.InstallTool) is { } gap && Ui is not null; attempt++)
            {
                var choice = await Ui.ResolveMissingAsync(gap, capabilities.Missing);
                if (choice == MissingChoice.Cancel) return false;
                if (choice == MissingChoice.Continue) { capabilities = capabilities with { Missing = capabilities.Missing.Select(item => item == gap ? item with { Blocking = false } : item).ToList() }; continue; }
                if (!await FixAsync(gap.Fix, gap.Argument)) return false;
                capabilities = capabilities with { Missing = capabilities.Missing.Where(item => item != gap).ToList() };
            }
        }
        if (!inspectionOnly && intent.Kind == RequestKind.Build )
        {
            var toolRequest = resumeSession is not null ? request + "\n" + string.Join("\n", resumeSession.Tasks
                .Where(task => task.State == TaskState.Blocked).SelectMany(task => task.AffectedFiles)) : request;
            var approvedProfile = await ApproveProductionToolsAsync(profile, jobTeam, toolRequest, Core.Router().Filter(members, Core.RoutingFor(profile)));
            if (approvedProfile is null) return false;
            profile = approvedProfile;
            if (!projectless && members.Any(member => member.Adapter is AntigravityAdapter)
                && Trex.Core.Connections.ProductionTools.RequiredFor(jobTeam, toolRequest).Any(tool => tool.Id == "blender"))
                await EnsureAntigravityWorkspaceBindingAsync(profile);
        }
        var savedBlenderScriptHash = "";
        if (resumeSession is not null && RequestEngine.SavedBlenderStep(resumeSession) is { } savedStep && Ui is not null)
        {
            var savedProject = Project;
            var shownSession = Session;
            try
            {
                using var script = File.OpenRead(savedStep.Script);
                savedBlenderScriptHash = Convert.ToHexString(await SHA256.HashDataAsync(script));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReportPersistenceFailure(ex); return false; }
            // Full Access already covers routine local execution for this project; the script hash above still pins what runs.
            if (!FullAccessActive && !await Ui.ConfirmAsync("Run the saved Blender script?",
                $"Script: {savedStep.Script}\nOutput: {savedStep.Output}\nBlender executes this Python with your local account permissions. Review the script before running it.",
                "Run saved script", "Cancel")) return false;
            if (!ReferenceEquals(savedProject, Project) || !ReferenceEquals(shownSession, Session)) return false;
        }
        var localUrl = "";
        if (intent.Kind != RequestKind.Chat && intent.Wants(NeededCapability.LocalWeb) && intent.Targets.All(target => target.Kind != TargetKind.Loopback)
            && Trex.Core.Runtime.LocalWebServer.EntryPage(profile.Path) is { } entry && LocalServer(profile.Path) is { } server)
            localUrl = server.UrlFor(entry).AbsoluteUri;

        // Attachments: say what each agent receives and where it goes, then copy and convert.
        IReadOnlyList<Trex.Core.Attachments.Attachment> attachments = resumeSession?.InputAttachments ?? [];
        if (attachments.Count > 0 && !Settings.Permissions.ReadFiles)
        {
            Ui?.Toast("Reading attachments is turned off", "The saved question belongs to a request with attachments. Restore file-read permission before resuming. Your answers remain saved.", ToastKind.Info);
            return false;
        }
        if (PendingAttachments.Count > 0)
        {
            var filtered = Core.Router().Filter(members, Core.RoutingFor(profile));
            var kinds = PendingAttachments.Select(path => Trex.Core.Attachments.AttachmentService.Classify(path)).ToList();
            var extractFrames = false;
            if (kinds.Contains(Trex.Core.Attachments.AttachmentKind.Video) && Core.Attachments.CanExtractVideoFrames && Ui is not null)
                extractFrames = await Ui.ConfirmAsync("Prepare the video for the agents?", "Agents cannot watch videos. T-Rex can take 6 still frames and read the video details (duration, size, codecs) with ffmpeg on this computer. The video itself is not sent.", "Extract frames", "Details only");
            var folder = Path.Combine(Core.Platform.Paths.DataRoot, "attachments", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
            var (prepared, refused) = await Core.Attachments.PrepareAsync(folder, PendingAttachments, extractFrames, CancellationToken.None);
            var plan = Trex.Core.Attachments.AttachmentService.Plan(prepared, filtered.Select(member => (member.Adapter, member.Model, member.VisionModel)));
            var cloud = plan.Where(item => item.LeavesComputer).Select(item => item.Destination).Distinct().ToList();
            if (Ui is not null && prepared.Count > 0)
            {
                const string nl = "\n";
                var text = (cloud.Count > 0 ? $"These files may be sent to {string.Join(", ", cloud)}." : "These files stay on this computer (local agents only).") + nl + nl
                    + string.Join(nl + nl, plan.Select(item => $"{item.AgentName} ({item.Destination}):" + nl + "  " + string.Join(nl + "  ", item.Lines)))
                    + (refused.Count > 0 ? nl + nl + "Not attached:" + nl + "  " + string.Join(nl + "  ", refused) : "");
                if (!await Ui.ConfirmAsync($"Send {prepared.Count} attached file(s)?", text, "Send", "Cancel")) return false;
            }
            else if (refused.Count > 0) Ui?.Toast("Some files were not attached", string.Join(" ", refused), ToastKind.Info);
            attachments = prepared;
        }

        // Privacy: once per project, say which cloud services will receive project data.
        // One builder for the privacy notice, in the window and in the terminal: the hosted search provider is part of the list when the request can
        // use it, decided in the same place that adds its server.
        IReadOnlyList<string> destinations = TrexCore.CloudDestinations(Core.Router().Filter(members, Core.RoutingFor(profile)), intent, Settings.Permissions);
        if (Settings.Privacy.ExplainCloudUse && destinations.Count > 0 && !(projectless ? Settings.Privacy.CloudChatAcknowledged : profile.CloudUseAcknowledged) && Ui is not null)
        {
            var decisionId = Guid.NewGuid().ToString("N");
            var scope = projectless ? "Projectless chat" : "Selected workspace";
            var reason = "Cloud processing has not been acknowledged for this scope.";
            RecordPreflightApproval(decisionId, "cloud_disclosure", "pending", "Send request context to cloud providers", scope, reason);
            var ok = await Ui.ConfirmAsync("Your request goes to cloud services",
                projectless ? $"T-Rex sends your message to: {string.Join(", ", destinations)}. Their privacy terms apply. Local-only agents (Ollama) keep it on this computer."
                    : $"To work on \"{profile.Name}\", T-Rex sends your request and the project files the agents read to: {string.Join(", ", destinations)}. Their privacy terms apply. Local-only agents (Ollama) keep data on this computer.",
                "Continue", "Cancel");
            RecordPreflightApproval(decisionId, "cloud_disclosure", ok ? "accepted" : "declined", "Send request context to cloud providers", scope, reason);
            if (!ok) return false;
            if (projectless) { Settings.Privacy.CloudChatAcknowledged = true; SaveSettings(); }
            else { profile.CloudUseAcknowledged = true; Core.SettingsStore.SaveProject(profile); }
        }

        // Skills: the user's own additions go to every task. Under Team · Auto the planning model chooses any others per task from the
        // registered, enabled and permitted candidates; T-Rex only validates that choice. A Team's pinned skills are suggestions to the model.
        var teamPins = Trex.Core.Teams.DepartmentCustomization.SkillPins(Settings, jobTeam);
        var skillsStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        // Connections are not tied to a project folder: the same rules apply with or without one.
        var installedSkills = Core.Skills.Installed();
        var chosenSkills = SkillSelection.Resolve(installedSkills, SkillContext(request), SkillOverrides);
        var permittedSkills = installedSkills.Where(skill => SkillManager.PolicyAllows(skill.Manifest, Settings.Permissions,
            Settings.Approvals.AllowCommands, jobTeam?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst)).Select(skill => skill.Id).ToHashSet();
        chosenSkills = chosenSkills.Where(permittedSkills.Contains).ToArray();
        var active = Core.Skills.ForRequest(null, chosenSkills);
        // A skill the user switched on must reach the agent. If it cannot (its files changed, a permission is denied), say so instead of dropping it.
        foreach (var skill in installedSkills.Where(skill => chosenSkills.Contains(skill.Id, StringComparer.OrdinalIgnoreCase)
            && !active.Instructions.Any(item => item.Id == skill.Id) && !active.NeedApproval.Any(item => item.Skill.Id == skill.Id) && skill.Manifest.Kind == SkillKind.Instructions))
            Ui?.Toast("Skill not used: " + skill.Manifest.Name, Core.Skills.IntegrityProblem(skill) ?? "It could not be supplied.", ToastKind.Info);
        var instructions = active.Instructions.ToList();
        var servers = active.McpServers.ToList();
        // The library is an open toolbox in every team mode: everything registered, enabled and permitted is a candidate, and the planning
        // model picks per task. (It used to be built only when Auto matched a team from the request's words, so most requests, and every
        // picked team, planned with an empty library and no skill reached an agent.) Browser and computer-control tools stay with the
        // capability plan, which checks their own permission switches before routing them; every other entry is a candidate.
        var routedTools = CapabilityRouting.KnownTools.Keys.Concat(capabilities.Tools.Select(tool => tool.SkillId)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidateSkills = inspectionOnly ? [] : SkillSelection.LibraryCandidates(installedSkills, projectless ? null : profile.Skills, SkillOverrides,
            permittedSkills, chosenSkills, routedTools).ToList();
        var candidateActive = candidateSkills.Count == 0 ? null : Core.Skills.ForRequest(null, candidateSkills.Select(skill => skill.Id).ToArray());
        var candidateContexts = candidateActive?.Instructions.ToList() ?? [];
        var candidateServers = candidateActive?.McpServers.ToList() ?? [];
        // A candidate that needs consent stays in the library, so a service the user just connected (permissions "ask each time") is not
        // invisible to the planner. Auto decides who chooses; it never grants consent: when Full Access or Trust this session does not
        // already answer the question, the engine asks once, before the first step the planner gave it to, and withholds it if refused.
        var consentAnswered = Settings.Approvals.Mode == ApprovalMode.TrustSession || Access.Allows(AccessEffect.SkillConsent);
        var candidatesNeedingConsent = consentAnswered ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : (candidateActive?.NeedApproval ?? []).Select(item => item.Skill.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (skill, _) in candidateActive?.NeedApproval ?? []) Core.Skills.AddApproved(skill, candidateContexts, candidateServers);
        // Skills in T-Rex's catalog that are not installed yet are candidates too: the best skill for a request is often one nobody installed
        // in advance. Chosen, it is installed for the step after one question (see RequestEngine.InstallChosenSkillAsync).
        var catalogCandidates = inspectionOnly || Core.Skills.SafeMode ? [] : SkillSelection.InstallableFromCatalog(Core.Skills.Catalog().Skills, installedSkills,
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
            // A hosted tool sends data off this computer, so Local only, a team that prefers local, or MCP or network switched off keeps it out.
            hostedTools: Settings.Permissions is { McpTools: true, Network: true } && Settings.Routing != RoutingPreset.LocalOnly
                && jobTeam?.Efficiency != Trex.Core.Teams.EfficiencyHint.LocalFirst)
            .Where(manifest => !chosenSkills.Contains(manifest.Id) && !routedTools.Contains(manifest.Id)
                && SkillManager.PolicyAllows(manifest, Settings.Permissions, Settings.Approvals.AllowCommands, false)).ToList();
        var candidatesToInstall = catalogCandidates.Select(manifest => manifest.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidateSet = CapabilityCandidateSet.Build(
            candidateSkills.Select(SkillSelection.Describe).Concat(catalogCandidates.Select(SkillSelection.DescribeCatalog)),
            suggestions: teamPins);
        var skillPreparationMs = System.Diagnostics.Stopwatch.GetElapsedTime(skillsStarted).TotalMilliseconds;
        foreach (var (skill, ask) in active.NeedApproval)
        {
            // In "Trust this session" skills are allowed; otherwise T-Rex asks once for this request.
            // Full Access or a trusted folder covers the skills the request needs, so nothing is asked.
            // Team · Auto chose these skills for this request itself, so it never interrupts with a modal question either.
            // Consent is an execution question: Full Access or Trust this session answer it. Auto (who chooses) never does.
            if (Settings.Approvals.Mode == ApprovalMode.TrustSession || Access.Allows(AccessEffect.SkillConsent)) { Core.Skills.AddApproved(skill, instructions, servers); continue; }
            if (Ui is null) break;
            var decisionId = Guid.NewGuid().ToString("N");
            var operation = string.Join(", ", ask.Select(SkillText.Permission));
            const string reason = "The selected skill requests capabilities that need consent.";
            RecordPreflightApproval(decisionId, "skill_capability", "pending", operation, "Current request", reason);
            var allow = await Ui.ConfirmAsync($"Use the skill \"{skill.Manifest.Name}\"?",
                $"For this request it wants to: {string.Join(", ", ask.Select(SkillText.Permission))}. {SkillText.Trust(skill.Manifest.Trust)}.", "Allow for this request", "Skip");
            RecordPreflightApproval(decisionId, "skill_capability", allow ? "accepted" : "declined", operation, "Current request", reason);
            if (allow) Core.Skills.AddApproved(skill, instructions, servers);
        }

        var engineCreateStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        // Each run starts with every skill on: what was switched off belonged to the run that ended.
        RunSkillsOff.Clear();
        RequestEngine engine;
        var grantOwner = new GrantOwner();
        var grantsFullAccess = false;
        try
        {
            if (continueFrom is not null && ReferenceEquals(continueFrom, Session)) AutoCompactIfNeeded();
            var previous = continueFrom is null ? "" : ConversationContext(Thread.Where(turn => turn.Id != continueFrom.Id).Append(continueFrom));
            if (uncertainNote.Length > 0) previous += uncertainNote;
            var fullAccess = CaptureNativeWorkspaceGrant(profile, grantOwner);
            grantsFullAccess = fullAccess?.Invoke() == true;
            var teamName = teamId is not null ? Settings.Teams.FirstOrDefault(team => team.Id == teamId)?.Name ?? "" : "";
            // Approvals this run raises are attributed to its own chat and project and decided under its own grant, also in the background.
            var host = new RequestHost(this, new ApprovalOrigin(projectless ? null : profile, projectless ? "" : profile.Path, grantOwner));
            engine = Core.CreateRequest(profile.Path, request.Trim(), host, members, profile, instructions, servers, previous, continueFrom?.Id ?? "", cloneOf?.Id ?? "", jobTeam?.Name ?? teamName,
                attachments, jobTeam is null ? "" : Trex.Core.Teams.JobTeamCatalog.Brief(jobTeam) + (auto is null ? "" : "\n" + auto.Selection.Describe(id =>
                    Trex.Core.Teams.DepartmentCustomization.Catalog(Settings, profile).FirstOrDefault(team => team.Id == id)?.Name ?? id)), chosenMode, localUrl, capabilities, projectless, intent, submittedAt, submissionStamp, inspectionOnly,
                resumeSession: resumeSession, savedBlenderScriptHash: savedBlenderScriptHash,
                nativeWorkspaceAutonomy: fullAccess,
                // The run keeps its own project's write permission while it is parked and another chat is on screen.
                workspaceWriteAllowed: projectless ? null : () => (Project is { } active && SessionStore.SamePath(active.Path, profile.Path) ? active : profile) is { AllowWrites: not false }
                    && (!grantsFullAccess || fullAccess?.Invoke() == true),
                candidates: candidateSet, candidateSkills: candidateContexts, candidateServers: candidateServers, candidatesNeedingConsent: candidatesNeedingConsent, spareMembers: SpareMembersFor(profile, members),
                candidatesToInstall: candidatesToInstall, installCandidateSkill: InstallCatalogSkillAsync,
                candidateEndpoints: catalogCandidates.Where(manifest => manifest.Mcp is not null).ToDictionary(manifest => manifest.Id, manifest => manifest.Mcp!.Url, StringComparer.OrdinalIgnoreCase),
                skillsOffForRun: RunSkillsOff);
            // Read-only discussion does not resolve uncertainty or authorize a later write replay.
            if (inspectionOnly)
            {
                engine.Session.RecoveryCheckpoints.AddRange(unresolvedWrites);
                // Added outside RequestEngine.Checkpoint, so the list is trimmed here as well.
                RequestEngine.TrimCheckpoints(engine.Session.RecoveryCheckpoints);
            }
        }
        catch (InvalidOperationException ex)
        {
            QueueComposerMessage(request, "agent-route");
            Ui?.Toast("Could not start", ex.Message, ToastKind.Error);
            return false;
        }

        // The new turn continues the conversation on screen, or starts a new one.
        if (_side is not null) engine.Session.ParentSessionId = _side.ParentRootId;
        // A thread opened in the main chat keeps being a thread: its next turn is listed under the chat it came from, not as a chat of its own.
        else if ((continueFrom ?? Session)?.ParentSessionId is { Length: > 0 } threadOf) engine.Session.ParentSessionId = threadOf;
        if (!engine.PersistBeforeDispatch())
        {
            QueueComposerMessage(request, "draft");
            Ui?.Toast("Message could not be saved to history", engine.Session.PersistenceWarning, ToastKind.Error);
            return false;
        }
        if (continueFrom is not null && !ReferenceEquals(engine.Session, continueFrom))
        {
            if (Thread.Count == 0 || Thread[^1].Id != continueFrom.Id) { LoadThread(continueFrom); Thread.Add(continueFrom); }
        }
        else if (continueFrom is null) Thread.Clear();
        Messages.Clear(); Timeline.Clear(); LiveEvents.Clear(); Tasks.Clear(); AgentStates.Clear();
        PendingAttachments.Clear();
        LastAttachments = attachments;
        Engine = engine;
        _teamNow = teamNow;
        grantOwner.Session = engine.Session;
        if (grantsFullAccess) { engine.Session.FullAccess = true; GrantChat(engine.Session.Id, projectless ? "" : profile.Path); }
        Session = engine.Session;
        if (SkillOverrides.Count > 0) engine.Session.SkillOverrides = new Dictionary<string, bool>(SkillOverrides, StringComparer.OrdinalIgnoreCase);
        // This chat keeps its own agents and models; nothing chosen here reaches another chat.
        engine.Session.AgentIds = ChatAgents?.ToList();
        engine.Session.AgentModels = ChatModels.Count > 0 ? new Dictionary<string, string>(ChatModels, StringComparer.OrdinalIgnoreCase) : null;
        Core.Log.Write("request_preparation_timing", new { session = engine.Session.Id, kind = intent.Kind.ToString(), classificationMs, memberSelectionMs, autoTeamsMs, capabilityPlanMs, skillPreparationMs,
            engineCreateMs = System.Diagnostics.Stopwatch.GetElapsedTime(engineCreateStarted).TotalMilliseconds,
            elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(submissionStamp).TotalMilliseconds });
        if (_side is not null) { }
        else if (Project is { } activeProject)
        {
            activeProject.LastSessionId = engine.Session.Id;
            try { Core.SettingsStore.SaveProject(activeProject); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReportPersistenceFailure(ex); }
        }
        else State.LastChatSessionId = engine.Session.Id;
        Question = engine.Session.Question;
        var runtimeRefreshQueued = 0;
        void QueueRuntimeRefresh()
        {
            if (Interlocked.Exchange(ref runtimeRefreshQueued, 1) != 0) return;
            App.Post(() =>
            {
                Interlocked.Exchange(ref runtimeRefreshQueued, 0);
                if (ReferenceEquals(Engine, engine)) RuntimeChanged?.Invoke();
            });
        }
        engine.RuntimeEventAdded += _ => QueueRuntimeRefresh();
        ObserveDownloadActivity(engine.Session, QueueRuntimeRefresh);
        engine.MessageAdded += message => App.Post(() => { if (ReferenceEquals(Session, engine.Session)) Messages.Add(message); });
        engine.ActivityAdded += (agent, activity) => App.Post(() =>
        {
            if (!ReferenceEquals(Session, engine.Session)) return;
            LiveEvents.Add(new LiveWorkEvent(DateTimeOffset.UtcNow, agent, activity));
            if (LiveEvents.Count > 120) LiveEvents.RemoveAt(0);
            AgentActivityReceived?.Invoke(agent, activity);
        });
        engine.TimelineAdded += entry => App.Post(() => { if (ReferenceEquals(Session, engine.Session)) { Timeline.Add(entry); if (Timeline.Count > 2000) Timeline.RemoveAt(0); } });
        engine.TaskChanged += task => App.Post(() => { if (ReferenceEquals(Session, engine.Session)) UpsertTask(task); });
        engine.AgentChanged += state => App.Post(() => { if (ReferenceEquals(Session, engine.Session)) { AgentStates[state.AgentId] = state; AgentChanged?.Invoke(state); } });
        engine.SessionChanged += _ => App.Post(() => { if (ReferenceEquals(Session, engine.Session)) SessionChanged?.Invoke(); });
        _cancel = new CancellationTokenSource();
        State.UnfinishedSession = engine.Session.Id;
        ComposerChatId = engine.Session.Id;
        SetDraftQueueReason("");
        ClearDraft(ComposerChatId);
        SaveState();
        using (PerfDiagnostics.Time("ev.SessionChanged")) SessionChanged?.Invoke();
        var started = DateTimeOffset.UtcNow;
        var previousOutcome = engine.Session.Outcome;
        var token = _cancel.Token;
        var run = Task.Run(async () =>
        {
            Session result;
            try { result = await engine.RunAsync(token); }
            catch (Exception ex)
            {
                Core.Log.Error("request_crash", ex);
                result = engine.Session;
            }
            App.Post(() => Finish(engine, result, previousOutcome, started));
        });
        // Closing the app waits for this task, so the run reaches a terminal state and writes its own last session before exit.
        lock (_runTasks) _runTasks[engine.Session.Id] = run;
        return true;
    }

    private void Finish(RequestEngine engine, Session session, Outcome? previousOutcome, DateTimeOffset started)
    {
        if (!ReferenceEquals(Engine, engine)) { FinishParked(engine, session); return; }
        lock (_runTasks) _runTasks.Remove(engine.Session.Id);
        LastBaseline = engine.Baseline ?? LastBaseline;
        StopDownloadActivity();
        Engine = null;
        RunSkillsOff.Clear();
        _cancel?.Dispose();
        _cancel = null;
        Question = session.Question;
        _stopRequestedAt = null;
        State.UnfinishedSession = "";
        SaveState();
        using (PerfDiagnostics.Time("ev.SessionChanged")) SessionChanged?.Invoke();
        // A run that ended partly or failed late (a QA step hit a quota) can still have produced the deliverable, so the panel hears about every finished run.
        if (ReferenceEquals(session, engine.Session) && session.Status is not (SessionStatus.Running or SessionStatus.WaitingForInput or SessionStatus.WaitingForApproval or SessionStatus.Paused or SessionStatus.Stopping)
            && (session.CompletedAt is not null || session.Status is SessionStatus.Partial or SessionStatus.Failed or SessionStatus.Unverified)
            && (!ReferenceEquals(previousOutcome, session.Outcome) || !SessionStatusText.IsSuccessful(session.Status)))
            RequestFinished?.Invoke(session);
        if (ReferenceEquals(session, engine.Session) && !Core.SafeMode && session.Project.Length > 0 && Core.SettingsStore.LoadProject(session.Project).MemoryAutoCapture
            && session.Status is SessionStatus.Complete or SessionStatus.CompleteWithFallback or SessionStatus.Partial)
        {
            var projectPath = session.Project;
            _ = Task.Run(() =>
            {
                try { if (MemoryDistiller.Capture(Core.Memory, projectPath, session) > 0) App.Post(NotifyConnectionsChanged); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { Core.Log.Error("memory_capture_failed", ex); }
            });
        }
        if (!ReferenceEquals(session, engine.Session) || CompletionChime.NeedsAttention(session, previousOutcome) is not bool needsAttention) return;
        var seconds = (DateTimeOffset.UtcNow - started).TotalSeconds;
        var n = Settings.Notifications;
        if (!n.Enabled || Ui is not { } ui) return;
        if (seconds >= n.MinimumSeconds && (needsAttention ? n.OnFailure : n.OnComplete))
            ui.Notify(SessionStatusText.Label(session.Status, session.Outcome?.ProductionReady == true, session.Outcome?.ReviewStatus ?? ""),
                session.Outcome?.Headline ?? session.Title, needsAttention ? ToastKind.Error : ToastKind.Success);
        if (n.SoundEnabled && n.SoundVolume > 0 && (!needsAttention || n.SoundOnFailure) && CompletionChime.IsAvailable)
            _ = PlayCompletionChimeAsync(n.CompletionSound, n.SoundVolume, needsAttention);
    }

    private async Task PlayCompletionChimeAsync(string tone, int volume, bool needsAttention)
    {
        if (!await CompletionChime.PlayAsync(tone, volume, needsAttention))
            Core.Log.Write("completion_sound_unavailable", new { tone, needsAttention });
    }

    private void UpsertTask(TaskItem task)
    {
        var index = Tasks.ToList().FindIndex(item => item.Id == task.Id);
        if (index >= 0) Tasks[index] = task; else Tasks.Add(task);
    }

    /// <summary>
    /// Live steering. A message sent while a request runs is delivered at once: a status question gets real telemetry,
    /// anything else becomes a course correction for the steps that start next. The running work is never aborted or reset.
    /// Returns null when nothing is running.
    /// </summary>
    /// <summary>Messages the user steered into a running request, with the reply T-Rex gave at once. The chat shows them in order.</summary>
    public System.Collections.ObjectModel.ObservableCollection<SteerTurn> SteerTurns { get; } = new();

    public Trex.Core.Orchestration.SteerReply? Steer(string text)
    {
        if (Engine is not { } engine || string.IsNullOrWhiteSpace(text)) return null;
        var reply = engine.Steer(text);
        var now = DateTimeOffset.UtcNow;
        SteerTurns.Add(new SteerTurn(Session?.Id ?? "", now, text.Trim(), reply.Text, reply.Kind));
        while (SteerTurns.Count > 60) SteerTurns.RemoveAt(0);
        LiveEvents.Add(new LiveWorkEvent(now, "You", new AgentActivity(ActivityKind.Status, text.Trim()) { NativeType = "user_steer" }));
        LiveEvents.Add(new LiveWorkEvent(now, "T-Rex", new AgentActivity(ActivityKind.Status, reply.Text) { NativeType = reply.Kind == Trex.Core.Orchestration.SteerKind.Status ? "status_reply" : "steer_ack" }));
        while (LiveEvents.Count > 120) LiveEvents.RemoveAt(0);
        RuntimeChanged?.Invoke();
        // The instant line above only confirms receipt. The leader model then answers for real, in the chat, under the message.
        if (reply.Kind == Trex.Core.Orchestration.SteerKind.Correction)
        {
            var turn = SteerTurns[^1];
            // The run's token source is disposed when the run ends; a disposed source means there is no run left to answer for.
            CancellationToken token;
            try { token = _cancel?.Token ?? CancellationToken.None; }
            catch (ObjectDisposedException) { token = new CancellationToken(canceled: true); }
            _ = Task.Run(async () =>
            {
                var outcome = await SteerAnswer(() => engine.AnswerSteerAsync(text, token)).ConfigureAwait(false);
                if (outcome.Failure is { } failure)
                {
                    // Only the exception type is logged: the message could quote the user's correction.
                    Core.Log.Write("steer_answer_failed", new { error = failure.GetType().Name });
                    App.Post(() =>
                    {
                        LiveEvents.Add(new LiveWorkEvent(DateTimeOffset.UtcNow, "T-Rex", new AgentActivity(ActivityKind.Status, SteerAnswerFailedText) { NativeType = "steer_answer_failed" }));
                        RuntimeChanged?.Invoke();
                    });
                    return;
                }
                if (string.IsNullOrWhiteSpace(outcome.Answer)) return;
                var answer = outcome.Answer;
                App.Post(() =>
                {
                    var index = SteerTurns.IndexOf(turn);
                    if (index >= 0) SteerTurns[index] = turn with { Reply = answer };
                    LiveEvents.Add(new LiveWorkEvent(DateTimeOffset.UtcNow, engine.Leader.Name, new AgentActivity(ActivityKind.Status, answer) { NativeType = "steer_answer" }));
                    RuntimeChanged?.Invoke();
                });
            });
        }
        return reply;
    }

    internal const string SteerAnswerFailedText = "The leader could not answer your message. Your update was still recorded, and the steps that start from now on follow it.";

    /// <summary>Runs the leader's answer to a steering message and returns a failure instead of letting it vanish in a background task.</summary>
    internal static async Task<(string? Answer, Exception? Failure)> SteerAnswer(Func<Task<string?>> answer)
    {
        try { return (await answer().ConfigureAwait(false), null); }
        catch (OperationCanceledException) { return (null, null); }
        catch (Exception ex) { return (null, ex); }
    }

    public void Cancel()
    {
        // Say that a stop is in progress before the token is cancelled: the screen must not keep claiming work is happening.
        Engine?.RequestStop();
        _stopRequestedAt = DateTimeOffset.UtcNow;
        _answer?.TrySetResult(null);
        _cancel?.Cancel();
        CancelSignInWatch();
    }

    private DateTimeOffset? _stopRequestedAt;

    /// <summary>How long a stop may go unconfirmed before the screen says so and offers the person a choice.</summary>
    public static readonly TimeSpan StopConfirmWindow = TimeSpan.FromSeconds(10);

    /// <summary>True once a stop has gone unconfirmed past the window. The request is still not called stopped: nobody knows yet.</summary>
    public static bool StopUnconfirmedAfter(DateTimeOffset? requestedAt, DateTimeOffset now) =>
        requestedAt is { } at && now - at >= StopConfirmWindow;

    public bool StopUnconfirmed => StopUnconfirmedAfter(_stopRequestedAt, DateTimeOffset.UtcNow);

    /// <summary>
    /// The person chose to stop waiting. This is the only place a stop becomes Cancelled without the agent confirming it, and the words say
    /// that the process may still be finishing rather than pretending it ended.
    /// </summary>
    public void CloseStopped()
    {
        if (Engine is not { } engine) return;
        var session = engine.Session;
        engine.AbandonStop("Stopped. The agent did not confirm; its process may still be finishing in the background.");
        _stopRequestedAt = null;
        Finish(engine, session, session.Outcome, DateTimeOffset.UtcNow);
    }

    /// <summary>The editor the user chose on the Agents page, when the scan still finds it.</summary>
    public Trex.Core.Agents.DiscoveredItem? PreferredEditor =>
        (Settings.PreferredEditor.Length > 0 ? Scan?.Items.FirstOrDefault(item => item.Id == Settings.PreferredEditor && item.Location.Length > 0) : null)
        ?? Editors().FirstOrDefault();

    public bool OpenInEditor(string path) =>
        PreferredEditor is { } editor && Trex.Core.Agents.Editors.Open(Core.Platform, editor.Id, editor.Location, path, Core.Log);

    /// <summary>
    /// The one confirmation before a run is stopped. Every Stop control goes through it, so two of them can never
    /// differ in how much they ask first.
    /// </summary>
    public async Task<bool> ConfirmStopAsync() =>
        Ui is not { } ui || Session is not { Mode: "build" }
        || await ui.ConfirmAsync("Stop this request?", "Running agents are stopped. Files they already changed stay changed (Undo is in the result when a snapshot exists).", "Stop", "Keep running");

    public void Pause() => Engine?.Pause();

    /// <summary>The chat that was working when the app last stopped, or an empty id when nothing was cut off.</summary>
    public string UnfinishedSessionId => State.UnfinishedSession;

    /// <summary>The person has been shown the interrupted chat, so the notice is not raised again.</summary>
    public void ClearUnfinishedSession()
    {
        if (State.UnfinishedSession.Length == 0) return;
        State.UnfinishedSession = "";
        SaveState();
    }
    public void Resume() => Engine?.Resume();

    /// <summary>Enabled agents outside this request's team: only ever offered as "enable one more agent" when nobody on the team can take work.</summary>
    private IReadOnlyList<Trex.Core.Orchestration.TeamMember> SpareMembersFor(ProjectProfile profile, IReadOnlyList<Trex.Core.Orchestration.TeamMember> members)
    {
        try { return Core.BuildMembers(profile, null, null, ChatModels).Where(spare => members.All(member => !member.Id.Equals(spare.Id, StringComparison.OrdinalIgnoreCase))).ToList(); }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>Applies a one-click fix for a missing capability. Returns false when the user has to act elsewhere first.</summary>
    /// <summary>Only the permission-style gaps share one dialog; anything that needs a page, an install or a different agent keeps its own.</summary>
    private static bool AskTogether(MissingCapability item) => item.Fix is RecoveryKind.EnableBrowser or RecoveryKind.EnableComputerControl
        or RecoveryKind.EnableCommands or RecoveryKind.AllowFileChanges or RecoveryKind.EnableNetwork or RecoveryKind.EnableMcp;

    public async Task<bool> FixAsync(RecoveryKind fix, string argument)
    {
        var permissions = Settings.Permissions;
        switch (fix)
        {
            case RecoveryKind.EnableBrowser: permissions.Browser = true; break;
            case RecoveryKind.EnableComputerControl: permissions.ComputerControl = true; break;
            case RecoveryKind.EnableCommands: permissions.RunCommands = true; break;
            case RecoveryKind.AllowFileChanges: permissions.WriteProject = true; break;
            case RecoveryKind.EnableNetwork: permissions.Network = true; break;
            case RecoveryKind.EnableMcp: permissions.McpTools = true; break;
            case RecoveryKind.TurnOnTool: Core.Skills.SetEnabled(argument, true); NotifyConnectionsChanged(); break;
            case RecoveryKind.InstallTool:
            {
                // One install pipeline: silent for T-Rex's own catalog under Full Access, otherwise the one dialog; pinned, hashed and audited.
                if (Trex.Core.Integrations.IntegrationCatalog.Get(argument) is not { } entry) return false;
                var outcome = await Core.Installs.RunAsync(Trex.Core.Installs.CatalogIntegrationInstall.RequestFor(entry, "you"), Trex.Core.Installs.CatalogIntegrationInstall.Actions(Core.Integrations),
                    Access, Project?.Path ?? "", CancellationToken.None);
                var installed = outcome.Status == Trex.Core.Installs.InstallStatus.Installed;
                Ui?.Toast(installed ? "Installed" : outcome.Status == Trex.Core.Installs.InstallStatus.Declined ? "Not installed" : "Install failed", outcome.Message, installed ? ToastKind.Success : ToastKind.Error);
                NotifyConnectionsChanged();
                return installed;
            }
            case RecoveryKind.ConnectTool:
                if (Ui is null || !await Ui.ConnectToolAsync(argument)) return false;
                NotifyConnectionsChanged();
                break;
            case RecoveryKind.OpenProductionTools:
            {
                // Under Full Access a missing production tool is installed from T-Rex's catalog (pinned and hashed); otherwise the user reviews it in Tools.
                if (!Access.Allows(AccessEffect.CatalogInstalls) || Trex.Core.Connections.ProductionTools.FindDefinition(argument) is not { } tool) return false;
                if (Core.ProductionTools.Inspect(tool).Executable is not null) return true;
                try
                {
                    Ui?.Toast("Installing " + tool.Name, "Full Access is on, so T-Rex installs it now.", ToastKind.Info);
                    await Core.ProductionTools.InstallAsync(tool.Id, CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Ui?.Toast(tool.Name + " not installed", ex.Message, ToastKind.Error);
                    return false;
                }
                NotifyConnectionsChanged();
                Ui?.Toast("Installed", tool.Name + " is ready.", ToastKind.Success);
                return true;
            }
            default:
                return false;
        }
        SaveSettings();
        return true;
    }

    /// <summary>Shows a stored session in Home and Agent Room (read-only).</summary>
    public void ShowSession(Session session)
    {
        // Nothing in this process is running it and its recorded owner is gone, yet its saved state still says running: it stopped while
        // waiting for an answer, and the startup pass missed it. Marked here, where the person meets it, so the chat says what happened
        // instead of showing a Reply box and no question.
        if (Trex.Core.Sessions.SessionStatusText.IsActive(session.Status) && Engine?.Session.Id != session.Id
            && !_parked.ContainsKey(session.Id) && !RunningSessionIds.Contains(session.Id))
            Core.Sessions.MarkStopped(session);
        // A saved chat carries the words it was saved with, so a sentence fixed in the source never reaches it. The old line told people to
        // select an agent that is not offered any more; the saved text is rewritten here, once, when the chat is opened.
        if (session.Outcome is { } stored && stored.Reason.Contains("Select an agent with enforced read-only access", StringComparison.Ordinal))
        {
            stored.Reason = stored.Reason.Replace(
                "Your message is saved. Select an agent with enforced read-only access for a provider answer. ",
                "Your message is saved, not run: this chat recorded changes that were never checked, and no agent here can enforce read-only. ");
            Core.Sessions.Save(session);
        }
        // Opening the chat that is running in the background brings its live run back to the front.
        if (Engine is { } front && front.Session.Id == session.Id) return;
        if (IsRunning && !ParkRunning()) { Ui?.Toast("Answer the question first", "This chat is waiting for your answer. Answer it, then switch chats.", ToastKind.Info); return; }
        session = Unpark(session.Id) ?? session;
        LoadThread(session);
        Session = session;
        MarkRead(session);
        LastAttachments = session.InputAttachments;
        Question = session.Question;
        if (_side is not null) { }
        else if (Project is { } activeProject && Trex.Core.Sessions.SessionStore.SamePath(activeProject.Path, session.Project))
        {
            activeProject.LastSessionId = session.Id;
            Core.SettingsStore.SaveProject(activeProject);
        }
        else if (Project is null && session.Projectless) { State.LastChatSessionId = session.Id; SaveState(); }
        Messages.Clear(); Timeline.Clear(); LiveEvents.Clear(); Tasks.Clear(); AgentStates.Clear();
        foreach (var message in session.Messages) Messages.Add(message);
        foreach (var entry in session.Timeline) Timeline.Add(entry);
        foreach (var task in session.Tasks) Tasks.Add(task);
        LoadSkillOverrides();
        ComposerChatId = session.Id;
        using (PerfDiagnostics.Time("ev.SessionChanged")) SessionChanged?.Invoke();
    }

    /// <summary>New conversation: the last session stays in Sessions.</summary>
    public void ClearSession()
    {
        if (IsRunning && !ParkRunning()) { Ui?.Toast("Answer the question first", "This chat is waiting for your answer. Answer it, then start a new chat.", ToastKind.Info); return; }
        Session = null;
        ComposerChatId = NewChatId();
        SaveComposerChatId();
        _fullAccessProject = null; // a new chat starts with Full Access off (a trusted folder still grants it)
        Question = null;
        if (_side is not null) { }
        else if (Project is { } activeProject) { activeProject.LastSessionId = ""; Core.SettingsStore.SaveProject(activeProject); }
        else State.LastChatSessionId = "";
        SaveState();
        Thread.Clear();
        Messages.Clear(); Timeline.Clear(); LiveEvents.Clear(); Tasks.Clear(); AgentStates.Clear();
        // A new chat starts with no files attached: an old file must not ride on the next request. The last set is kept
        // so the composer can offer to put it back.
        AutoTeamLabel = "";
        LastChatAttachments = PendingAttachments.ToArray();
        PendingAttachments.Clear();
        LastAttachments = [];
        // A new chat is a clean slate for skills. The mode is the reader's choice and stays until they change it.
        LoadSkillOverrides();
        using (PerfDiagnostics.Time("ev.SessionChanged")) SessionChanged?.Invoke();
    }

    // -------------------------------------------------------- IEngineHost

    public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) => InlineApprovalAsync(request, cancellationToken);

    public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken)
    {
        return AwaitQuestionAsync(question, cancellationToken);
    }

    public void Answer(string? text)
    {
        ResolveLegacyQuestion(text);
    }

    // ---------------------------------------------------------------- state

    /// <summary>The chat the composer writes into: the open session, or the id of the new chat this window holds before anything is sent.</summary>
    public string ComposerChatId { get; private set; } = "";

    private static string NewChatId() => "new-" + Guid.NewGuid().ToString("N");

    /// <summary>The drafts of the project this window has open, or of the projectless chats.</summary>
    private Dictionary<string, string> Drafts => Project?.Drafts ?? State.Drafts;

    /// <summary>The text this chat left unsent, or an empty string.</summary>
    public string DraftFor(string chatId) => chatId.Length > 0 && Drafts.TryGetValue(chatId, out var text) ? text : "";

    /// <summary>
    /// The chat id a new, unsent conversation keeps. It is written down, so a draft typed before the app closed comes back in the same chat
    /// instead of being stranded under an id nothing will ask for again.
    /// </summary>
    private void ResumeDraftChat()
    {
        var stored = Project?.DraftChatId ?? State.DraftChatId;
        ComposerChatId = stored.Length > 0 ? stored : NewChatId();
        SaveComposerChatId();
    }

    private void SaveComposerChatId()
    {
        if (_side is not null) return;
        if (Project is { } project)
        {
            if (project.DraftChatId == ComposerChatId) return;
            project.DraftChatId = ComposerChatId;
            Core.SettingsStore.SaveProject(project);
        }
        else if (State.DraftChatId != ComposerChatId) State.DraftChatId = ComposerChatId;
    }

    /// <summary>Drops one chat's unsent text, so a sent request leaves nothing behind for another chat to inherit.</summary>
    public void ClearDraft(string chatId)
    {
        if (chatId.Length == 0 || !Drafts.Remove(chatId)) return;
        SaveState();
    }

    /// <summary>Keeps the unsent request of the chat it was typed in, so a crash never loses it and no other chat inherits it.</summary>
    public void SaveDraft(string text)
    {
        if (ComposerChatId.Length > 0)
        {
            if (string.IsNullOrEmpty(text)) Drafts.Remove(ComposerChatId);
            else Drafts[ComposerChatId] = text;
        }
        if (string.IsNullOrWhiteSpace(text)) SetDraftQueueReason("");
        _draftTimer ??= new System.Timers.Timer(800) { AutoReset = false };
        _draftTimer.Elapsed -= OnDraftTimer;
        _draftTimer.Elapsed += OnDraftTimer;
        _draftTimer.Stop();
        _draftTimer.Start();
    }

    private void OnDraftTimer(object? sender, System.Timers.ElapsedEventArgs e) => SaveState();

    public void SaveState()
    {
        try
        {
        if (Project is { } project && _side is null)
        {
            project.DraftAttachments = _draftAttachmentSnapshot.ToList();
            project.DraftChatId = ComposerChatId;
            project.ChatMode = State.ChatMode;
            Core.SettingsStore.SaveProject(project);
        }
        if (_primaryState)
        {
            if (Project is null) { State.DraftAttachments = _draftAttachmentSnapshot.ToList(); State.DraftChatId = ComposerChatId; }
            Core.SettingsStore.SaveState(State);
        }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReportPersistenceFailure(ex); }
    }

    private void RestoreDraftAttachments(IEnumerable<string>? paths)
    {
        _restoringDraftAttachments = true;
        try
        {
            PendingAttachments.Clear();
            foreach (var path in paths?.Take(Trex.Core.Attachments.AttachmentService.MaxFiles) ?? [])
                if (!string.IsNullOrWhiteSpace(path)) PendingAttachments.Add(path);
            _draftAttachmentSnapshot = PendingAttachments.ToArray();
        }
        finally { _restoringDraftAttachments = false; }
    }

    public void Shutdown()
    {
        // ShutdownRequested and Exit both call this; the second call must not wait again on work that is already done.
        if (_shutdown) return;
        _shutdown = true;
        StopDownloadActivity();
        StopGraphWatch();
        StopModelRefresh();
        _lifetime.Cancel();
        CancelSignInWatch();
        // Closing is not the user cancelling: the run is told why, so the state it saves reads Interrupted rather than Cancelled.
        Engine?.MarkClosing();
        foreach (var run in _parked.Values.ToArray()) run.Engine.MarkClosing();
        _cancel?.Cancel();
        CancelParked();
        CancellationTokenSource[] modelRefreshes;
        lock (_modelRefreshLock) modelRefreshes = _modelRefreshes.Values.Select(operation => operation.Cancellation).ToArray();
        foreach (var cancellation in modelRefreshes)
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (_web is not null) _ = _web.DisposeAsync().AsTask();
        // Every running request reaches a terminal state and writes its own last session, then the store's queue drains. Only then is
        // workspace state saved: saving it first would record a quit before the turns and the checkpoint of this run were on disk.
        Task[] runs;
        lock (_runTasks) runs = _runTasks.Values.ToArray();
        if (!SessionShutdown.WaitForWrites(Core.Sessions, runs))
            Core.Log.Write("shutdown_incomplete", new { running = runs.Length, queued = Core.Sessions.UnflushedSessions });
        SaveState();
    }
}

public enum ToastKind { Info, Success, Error }

/// <summary>What the workspace needs from the window.</summary>
public interface IWorkspaceUi
{
    void Toast(string title, string message, ToastKind kind);
    /// <summary>In-app toast plus an OS notification when the window is not active.</summary>
    void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false);
    Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel);
    Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request);
    /// <summary>Explains a missing capability and offers its fix.</summary>
    Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all);
    /// <summary>Every missing permission in one dialog, so a request does not open one dialog per capability. Falls back to the single dialog when the UI has no batch card.</summary>
    Task<MissingBatchChoice> ResolveMissingBatchAsync(IReadOnlyList<MissingCapability> missing) => Task.FromResult(MissingBatchChoice.Unavailable);
    /// <summary>One approval card with a checkbox per recommended tool. Handled is false when the UI has no such card (the per-tool flow is used instead).</summary>
    Task<ChecklistAnswer> ChecklistAsync(string title, string detail, IReadOnlyList<ChecklistItem> items) => Task.FromResult(new ChecklistAnswer(false, false, []));
    /// <summary>The one install dialog: what, the exact link, the pin, the hash and what it may run. Declines when the UI has no such dialog.</summary>
    Task<Trex.Core.Installs.InstallChoice> InstallApprovalAsync(Trex.Core.Installs.InstallDialogModel model) => Task.FromResult(Trex.Core.Installs.InstallChoice.Deny);
    /// <summary>Runs the connection wizard for a catalog tool. True when it ended connected.</summary>
    Task<bool> ConnectToolAsync(string skillId);
    /// <summary>Runs a program in T-Rex's own terminal panel. False when that is not possible, so no console window opens by surprise.</summary>
    bool RunInPanelTerminal(string program, IReadOnlyList<string> arguments, string folder, Action? finished = null) => false;
}

public enum MissingChoice { Fix, Continue, Cancel }

/// <summary>Unavailable means the UI has no batch card and the caller asks one capability at a time.</summary>
public enum MissingBatchChoice { Allow, Continue, Cancel, Unavailable }

public sealed record ChecklistItem(string Id, string Label, string Detail, bool Checked = true);
public sealed record ChecklistAnswer(bool Handled, bool Cancelled, IReadOnlyList<string> Selected);

/// <summary>One steering exchange in the chat: what the user sent mid-run and the immediate answer.</summary>
public sealed record SteerTurn(string SessionId, DateTimeOffset At, string Text, string Reply, Trex.Core.Orchestration.SteerKind Kind);
