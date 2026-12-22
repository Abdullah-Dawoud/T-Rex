using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

/// <summary>
/// Side threads: each chat can open threads of its own beside the browser. The browser stays where it is, the thread sits to its right,
/// and the main chat is not touched. A thread is a session with its own workspace, so it runs, asks and remembers like any other chat.
/// </summary>
public sealed partial class MainWindow
{
    private const double SplitMinWidth = 640, SplitMaxWidth = 1500;

    /// <summary>One open thread: its own workspace and the chat page that shows it.</summary>
    internal sealed class ThreadSlot(Workspace workspace, HomePage page, string parentRoot)
    {
        public Workspace Workspace { get; } = workspace;
        public HomePage Page { get; } = page;
        public string ParentRoot { get; } = parentRoot;
    }

    private readonly List<ThreadSlot> _threadSlots = [];
    private ThreadSlot? _threadSlot;
    private readonly Grid _dock = new() { ColumnDefinitions = new ColumnDefinitions("*,5,*") };
    private readonly Border _threadHost = new();
    private readonly GridSplitter _dockSplitter = new() { Width = 5, ResizeDirection = GridResizeDirection.Columns, Background = Avalonia.Media.Brushes.Transparent };
    /// <summary>The chat whose thread the person closed: its browser does not bring the thread back until they ask.</summary>
    private string _threadDismissedFor = "";

    internal bool SideThreadRunning => _threadSlots.Any(slot => slot.Workspace.IsRunning);

    /// <summary>The thread shown beside the browser now, if any.</summary>
    internal Workspace? SideThreadWorkspace => _threadSlot?.Workspace;

    private void ShutdownSideThreads()
    {
        foreach (var slot in _threadSlots) { slot.Workspace.Shutdown(); App.Untrack(slot.Workspace); }
        _threadSlots.Clear();
        _threadSlot = null;
    }

    /// <summary>Opens a thread of the open chat beside the browser: <paramref name="headId"/> when given, else the newest one, else a new one.</summary>
    public void OpenSideThread(string? headId = null, bool force = false)
    {
        var root = _workspace.ConversationRootId;
        if (root.Length == 0 || _panelWindow is not null || !force && !PanelOpen) return;
        if (!force && _threadDismissedFor == root) return;
        if (force) ShowPanel();
        if (_threadSlot is { } open && open.ParentRoot == root && headId is null) return;
        _threadDismissedFor = "";
        var slot = headId is null ? SlotFor(root, NewestThreadId(root)) : SlotFor(root, headId);
        ShowSlot(slot);
    }

    /// <summary>Opens a thread that belongs to the chat on screen, or starts a new one.</summary>
    public void NewSideThread()
    {
        var root = _workspace.ConversationRootId;
        if (root.Length == 0) return;
        _threadDismissedFor = "";
        // A thread that has not sent anything yet is the new thread: another empty one would only sit beside it.
        if (_threadSlot is { } shown && shown.ParentRoot == root && shown.Workspace.Session is null) return;
        ShowSlot(SlotFor(root, null));
    }

    private string? NewestThreadId(string root) =>
        SessionThreads.HeadsOf(root, _workspace.Core.Sessions.List()).FirstOrDefault()?.Id;

    private ThreadSlot SlotFor(string root, string? headId, Trex.Core.Settings.ProjectProfile? project = null, bool useProject = false)
    {
        if (headId is not null)
        {
            var existing = _threadSlots.FirstOrDefault(slot => slot.ParentRoot == root
                && (slot.Workspace.Session?.Id == headId || slot.Workspace.Thread.Any(turn => turn.Id == headId)));
            if (existing is not null) return existing;
        }
        var owner = useProject ? project : _workspace.Project;
        var workspace = new Workspace(_workspace.Core, owner?.Path, new SideThreadScope(root, owner)) { Ui = this };
        if (headId is not null && _workspace.Core.Sessions.Load(headId) is { } saved) workspace.ShowSession(saved);
        var slot = new ThreadSlot(workspace, new HomePage(this, workspace), root);
        workspace.SessionChanged += () => { if (slot == _threadSlot) UpdateThreadHeader(); };
        App.Track(workspace);
        _threadSlots.Add(slot);
        return slot;
    }

    private void ShowSlot(ThreadSlot slot)
    {
        var first = _threadSlot is null;
        _threadSlot = slot;
        // One chat page has one parent: the column built for the thread shown before lets go of it first.
        if (_threadHost.Child is DockPanel previous) previous.Children.Clear();
        _ = slot.Page.View;
        slot.Page.OnShown();
        _threadHost.Child = BuildThreadColumn(slot);
        if (!first) return;
        if (_panelWindow is not null) return;
        // The thread takes the side panel on its own: a click on its dot shows the chat, not the browser. Closing it gives the browser back.
        _sidePanel.Child = null;
        _dock.Children.Clear();
        _threadHost.BorderThickness = new Thickness(0);
        _sidePanel.Child = _threadHost;
        _shell.ColumnDefinitions[3].Width = new GridLength(0);
        UpdateLayoutForWidth();
    }

    /// <summary>Closes the thread column and gives the browser the whole panel again. <paramref name="dismiss"/>: the person closed it, so the browser stops offering it for this chat.</summary>
    public void CloseSideThread(bool dismiss)
    {
        if (_threadSlot is null) return;
        if (dismiss) _threadDismissedFor = _workspace.ConversationRootId;
        _threadSlot = null;
        _threadHost.Child = null;
        _dock.Children.Clear();
        RestorePanel();
        _shell.ColumnDefinitions[3].Width = new GridLength(0);
        UpdateLayoutForWidth();
    }

    /// <summary>When the main chat changes, its threads are not the new chat's: the column closes, and the browser offers the new chat's own.</summary>
    private void KeepSideThreadWithChat()
    {
        KeepPanelWithChat();
        if (_threadSlot is { } slot && slot.ParentRoot != _workspace.ConversationRootId) CloseSideThread(dismiss: false);
    }

    // Whether the side panel is open belongs to the chat too; what is inside it is kept by the panel itself (WorkspacePanel.ChatMemory).
    private readonly Dictionary<string, bool> _panelOpenByChat = new(StringComparer.Ordinal);
    private string _panelChat = "";

    private void KeepPanelWithChat()
    {
        var root = _workspace.ConversationRootId;
        if (root == _panelChat) return;
        var first = _panelChat.Length == 0;
        if (!first) _panelOpenByChat[_panelChat] = _workspace.Settings.WorkspacePanelOpen;
        _panelChat = root;
        // The first chat of the run (or a new chat started from nothing) keeps the panel as the person left it.
        if (first || root.Length == 0) return;
        SetChatPanelOpen(_panelOpenByChat.TryGetValue(root, out var open) && open);
    }

    /// <summary>The chat's own panel, whichever page is showing (the chat can change behind Settings or Spino).</summary>
    private void SetChatPanelOpen(bool open)
    {
        if (PanelBelongsHere) { SetPanelOpen(open); return; }
        _workspace.Settings.WorkspacePanelOpen = open;
        _workspace.SaveSettings();
    }

    private readonly HashSet<string> _graphShownFor = new(StringComparer.Ordinal);

    private void ShowGraphForNewPlan()
    {
        var root = _workspace.ConversationRootId;
        if (root.Length == 0 || _workspace.Tasks.Count < 2 || !_workspace.IsRunning || !_graphShownFor.Add(root)) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { SetChatPanelOpen(true); if (!SpinoShown) _panel.Select(WorkspaceSurface.Graph); });
    }

    private Control BuildThreadColumn(ThreadSlot slot)
    {
        var title = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6) };
        title.Classes.Add("subtle");
        _threadTitle = title;
        title.Click += (_, _) => ShowThreadMenu(title);
        var add = Kit.IconButton(Icons.Plus, "New thread", NewSideThread);
        var close = Kit.IconButton(Icons.Close, "Close thread", () => CloseSideThread(dismiss: true));
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(4, 4, 4, 0) };
        header.Children.Add(title);
        Grid.SetColumn(add, 1); header.Children.Add(add);
        Grid.SetColumn(close, 2); header.Children.Add(close);
        var column = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        column.Children.Add(header);
        column.Children.Add(slot.Page.View);
        UpdateThreadHeader();
        return column;
    }

    private Button? _threadTitle;

    private void UpdateThreadHeader()
    {
        if (_threadTitle is null || _threadSlot is not { } slot) return;
        var name = slot.Workspace.Session is { Title.Length: > 0 } session ? session.Title : "New thread";
        var text = Kit.Text(name, "body");
        text.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        text.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        text.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
        _threadTitle.Content = text;
        AutomationProperties.SetName(_threadTitle, "Threads of this chat: " + name);
        ToolTip.SetTip(_threadTitle, "Switch thread");
    }

    private void ShowThreadMenu(Control anchor)
    {
        var menu = new ContextMenu();
        var root = _workspace.ConversationRootId;
        var shownId = _threadSlot?.Workspace.Session?.Id;
        foreach (var head in SessionThreads.HeadsOf(root, _workspace.Core.Sessions.List()))
        {
            var id = head.Id;
            var item = new MenuItem { Header = head.Title.Length > 0 ? head.Title : "Thread" };
            item.Click += (_, _) => OpenSideThread(id, force: true);
            menu.Items.Add(item);
        }
        // A thread that is still unsaved (its first request has not been sent) has no row yet; it stays reachable through the open column.
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var created = new MenuItem { Header = "New thread" };
        created.Click += (_, _) => NewSideThread();
        menu.Items.Add(created);
        menu.Open(anchor);
    }

    // ------------------------------------------------------------ threads the chat's agent owns

    /// <summary>Threads running at the same time under one chat. More would only fight for the same agents and usage.</summary>
    internal const int MaxRunningThreads = 4;

    private ThreadSlot? FindSlot(string threadId) => _threadSlots.FirstOrDefault(slot =>
        slot.Workspace.Session?.Id == threadId || slot.Workspace.Thread.Any(turn => turn.Id == threadId));

    /// <summary>The first turn of the thread that <paramref name="id"/> is a turn of: the id an agent is given and keeps.</summary>
    private string ThreadIdOf(string id, IReadOnlyList<SessionSummary> all) =>
        SessionThreads.RootId(id, all.GroupBy(item => item.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal));

    /// <summary>
    /// The agent of a chat opens a thread: a helper chat that runs on its own while the agent goes on, and that the agent owns.
    /// Runs on the UI thread. The reply tells the agent the id to collect the result with.
    /// </summary>
    internal async Task<object> StartOwnedThreadAsync(string callerSessionId, string task, string title)
    {
        var core = _workspace.Core;
        var all = core.Sessions.List();
        var (root, isThread) = SessionThreads.ChatOf(callerSessionId, all);
        if (root.Length == 0) throw new InvalidOperationException("This chat has no saved turn yet, so it cannot own a thread.");
        if (isThread) throw new InvalidOperationException("A thread cannot open threads. Do the work in this thread.");
        if (_threadSlots.Count(slot => slot.ParentRoot == root && slot.Workspace.IsRunning) >= MaxRunningThreads)
            throw new InvalidOperationException($"{MaxRunningThreads} threads are already running. Collect one result first.");
        var parent = core.Sessions.Load(callerSessionId);
        var profile = parent is null || parent.Projectless || parent.Project.Length == 0 ? null : core.SettingsStore.LoadProject(parent.Project);
        var slot = SlotFor(root, null, profile, useProject: true);
        // The thread sees nothing of the chat, so the first message carries a short brief of it. The agent need not write one.
        var brief = SessionThreads.ContextBrief(parent);
        if (!await slot.Workspace.StartAsync(brief.Length == 0 ? task.Trim() : brief + "\n\nTASK:\n" + task.Trim()))
        {
            _threadSlots.Remove(slot); slot.Workspace.Shutdown(); App.Untrack(slot.Workspace);
            throw new InvalidOperationException("The thread could not start.");
        }
        if (slot.Workspace.Session is { } started && title.Length > 0) started.Title = title.Length > 80 ? title[..80] : title;
        return new { thread_id = slot.Workspace.Session!.Id, state = "running", next = "Carry on. Call thread_result with this id when you need its result: it is yours to check and to report." };
    }

    /// <summary>The thread the agent's chat owns with this id (any of its turns), as a live session when it is open here, else as saved.</summary>
    internal (Session? Session, ThreadSlot? Slot, string Root) OwnedThread(string callerSessionId, string threadId)
    {
        var all = _workspace.Core.Sessions.List();
        var (root, _) = SessionThreads.ChatOf(callerSessionId, all);
        var id = ThreadIdOf(threadId, all);
        var summary = all.FirstOrDefault(item => item.Id == id);
        // A chat sees only its own threads.
        if (summary is null || summary.ParentSessionId != root) throw new KeyNotFoundException("This chat has no thread with that id. Call thread_list.");
        var slot = FindSlot(threadId) ?? FindSlot(id);
        if (slot?.Workspace.Session is { } live) return (live, slot, root);
        var head = SessionThreads.HeadsOf(root, all).FirstOrDefault(item => ThreadIdOf(item.Id, all) == id);
        return (head is null ? null : _workspace.Core.Sessions.Load(head.Id), slot, root);
    }

    internal object OwnedThreads(string callerSessionId)
    {
        var all = _workspace.Core.Sessions.List();
        var (root, _) = SessionThreads.ChatOf(callerSessionId, all);
        return SessionThreads.HeadsOf(root, all).Select(head =>
        {
            var id = ThreadIdOf(head.Id, all);
            var live = FindSlot(id)?.Workspace.Session;
            var status = live?.Status ?? head.Status;
            return new { thread_id = id, title = live?.Title.Length > 0 ? live.Title : head.Title, state = SessionStatusText.IsActive(status) ? "running" : SessionStatusText.IsSuccessful(status) ? "done" : status.ToString().ToLowerInvariant() };
        }).ToList();
    }

    /// <summary>Reads what a thread has produced. Waits up to <paramref name="waitSeconds"/> for it to finish; answers with its state when it has not.</summary>
    internal async Task<object> ThreadResultAsync(string callerSessionId, string threadId, int waitSeconds, CancellationToken token)
    {
        var until = DateTime.UtcNow.AddSeconds(Math.Clamp(waitSeconds, 0, 120));
        while (true)
        {
            var (session, _, _) = OwnedThread(callerSessionId, threadId);
            if (session is null) throw new KeyNotFoundException("That thread has no saved work yet.");
            var finished = SessionThreads.Finished(session.Status) || session.Status is SessionStatus.WaitingForInput or SessionStatus.WaitingForApproval;
            if (finished || DateTime.UtcNow >= until || token.IsCancellationRequested)
                return new { thread_id = threadId, finished, report = SessionThreads.Report(session) };
            await Task.Delay(1000, CancellationToken.None);
        }
    }

    /// <summary>The state and last few steps of a thread, for its owner to see early that it went wrong. Does not wait and does not stop it.</summary>
    internal object PeekThread(string callerSessionId, string threadId)
    {
        var (session, _, _) = OwnedThread(callerSessionId, threadId);
        if (session is null) throw new KeyNotFoundException("That thread has no saved work yet.");
        return new { thread_id = threadId, progress = SessionThreads.Progress(session), next = "If it is on the wrong path, call thread_send once it stops, or tell the person." };
    }

    /// <summary>Gives a thread another message, as the user would in it. The thread keeps its own history.</summary>
    internal async Task<object> SendToThreadAsync(string callerSessionId, string threadId, string text)
    {
        var (session, slot, root) = OwnedThread(callerSessionId, threadId);
        if (session is null) throw new KeyNotFoundException("That thread has no saved work yet.");
        slot ??= SlotFor(root, session.Id);
        if (slot.Workspace.IsRunning) throw new InvalidOperationException("The thread is still working. Collect its result first.");
        if (!await slot.Workspace.StartAsync(text.Trim())) throw new InvalidOperationException("The thread could not take the message.");
        return new { thread_id = threadId, state = "running" };
    }
}
