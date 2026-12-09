using System.Collections.ObjectModel;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Live work: the explicit messages exchanged by the user, T-Rex and the
/// agents, plus the task graph. Only messages agents actually sent and
/// actions T-Rex actually took appear here; hidden reasoning never does.
/// </summary>
public sealed class RoomPage(MainWindow window) : AppPage(window)
{
    private static string DisplayAgent(string name) => name is "T-Rex" or "Trex" or "AGEX" or "Agex" or "Tirex" or "TIREX" ? "T-Rex" : name;
    private readonly ObservableCollection<AgentMessage> _visible = [];
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBox _search = new() { PlaceholderText = "Search messages", MinWidth = 200 };
    private readonly ComboBox _agentFilter = new() { MinWidth = 150 };
    private readonly ComboBox _taskFilter = new() { MinWidth = 150 };
    private readonly ComboBox _typeFilter = new() { MinWidth = 150 };
    private readonly ToggleSwitch _follow = new() { IsChecked = true, OnContent = "Follow live", OffContent = "Follow live" };
    private readonly ToggleSwitch _tools = new() { IsChecked = true, OnContent = "Tool events", OffContent = "Tool events" };
    private readonly HashSet<string> _expanded = [];
    private readonly ContentControl _graph = new() { VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel _memory = Kit.Column(10);
    private readonly TextBlock _count = Kit.Text("", "caption");
    private TabControl? _tabs;
    private bool _allExpanded;
    private Avalonia.Threading.DispatcherTimer? _searchTimer;

    /// <summary>How long the search box waits for typing to pause before it filters the feed.</summary>
    internal static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>The messages the feed shows, for tests.</summary>
    internal IReadOnlyList<AgentMessage> VisibleMessages => _visible;

    /// <summary>How many times the feed was filtered, for tests.</summary>
    internal int FilterPasses { get; private set; }

    public override string Id => "room";
    public override string Title => "Live work";
    public override string Icon => Icons.Room;

    private static readonly (MessageType? Value, string Label)[] Types =
    [
        (null, "All types"), (MessageType.Assignment, "Assignment"), (MessageType.Question, "Question"), (MessageType.Answer, "Answer"),
        (MessageType.Result, "Result"), (MessageType.Review, "Review"), (MessageType.Revision, "Revision"), (MessageType.Status, "Status"),
        (MessageType.ToolEvent, "Tool event"), (MessageType.System, "T-Rex notice"),
    ];

    protected override Control Build()
    {
        AutomationProperties.SetName(_search, "Search messages");
        AutomationProperties.SetName(_agentFilter, "Filter by agent");
        AutomationProperties.SetName(_taskFilter, "Filter by task");
        AutomationProperties.SetName(_typeFilter, "Filter by message type");
        AutomationProperties.SetName(_follow, "Follow live");
        AutomationProperties.SetName(_tools, "Show tool events");
        _typeFilter.ItemsSource = Types.Select(type => type.Label).ToList();
        _typeFilter.SelectedIndex = 0;
        // Typing waits for a short pause, so a long session is not filtered once per character.
        _search.TextChanged += (_, _) => ScheduleSearch();
        _agentFilter.SelectionChanged += (_, _) => ApplyFilter();
        _taskFilter.SelectionChanged += (_, _) => ApplyFilter();
        _typeFilter.SelectionChanged += (_, _) => ApplyFilter();
        _tools.IsCheckedChanged += (_, _) => ApplyFilter();
        _list.ItemsSource = _visible;
        _list.ItemTemplate = new FuncDataTemplate<AgentMessage>((message, _) => message is null ? new Border() : MessageCard(message), supportsRecycling: false);
        Workspace.Messages.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                foreach (AgentMessage message in e.NewItems) if (Matches(message)) _visible.Add(message);
                UpdateCount();
                ScrollToEnd();
            }
            else ApplyFilter();
        };
        Workspace.SessionChanged += () => { RefreshFilters(); ApplyFilter(); RefreshGraph(); RefreshMemory(); };
        Workspace.Tasks.CollectionChanged += (_, _) => { RefreshFilters(); ScheduleGraph(); };
        Workspace.RuntimeChanged += ScheduleGraph;
        Workspace.RuntimeSelectionChanged += ScheduleGraph;
        Workspace.ProjectChanged += () => { RuntimeGraph.CloseWorkspace(_graph.Content as Control); _graphSession = null; RefreshGraph(); };
        Workspace.SettingsChanged += () => { if (_graph.Content is NexusGraphView nexus) nexus.RefreshContext(); };

        var toolbar = Kit.Wrap(_search, _agentFilter, _taskFilter, _typeFilter, _follow, _tools,
            Kit.Button("Expand all", ToggleExpandAll, "subtle", Icons.ChevronDown),
            Kit.Button("Copy visible", () => _ = Window.CopyAsync(string.Join("\n\n", _visible.Select(Format))), "subtle", Icons.Copy));
        var feed = new DockPanel();
        var header = Kit.Column(8, toolbar, _count);
        header.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(header, Dock.Top);
        feed.Children.Add(header);
        feed.Children.Add(_list);

        _tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "Conversation", Content = feed },
                new TabItem { Header = "Task graph", Content = _graph },
                new TabItem { Header = "Memory used", Content = new ScrollViewer { Content = _memory } },
            },
        };
        var page = new DockPanel { Margin = new Thickness(32, 16, 32, 16) };
        var title = Kit.PageHeader("Live work", "AI messages, task progress, and the memory shared with each agent.", Kit.Button("Activity", () => Window.Navigate("sessions")));
        DockPanel.SetDock(title, Dock.Top);
        page.Children.Add(title);
        page.Children.Add(_tabs);
        RefreshFilters();
        ApplyFilter();
        RefreshGraph();
        return page;
    }

    public override void OnShown() { RefreshFilters(); ApplyFilter(); RefreshGraph(); RefreshMemory(); }

    /// <summary>Opens the Task graph tab, so a frame harness can photograph that tab and not only the conversation.</summary>
    internal void ShowTaskGraph()
    {
        if (_tabs is not null) _tabs.SelectedIndex = 1;
        RefreshGraph();
    }

    private void RefreshMemory()
    {
        _memory.Children.Clear();
        MemoryUse[] uses = [];
        MemoryToolUse[] calls = [];
        if (Workspace.Session is { } session) lock (session) { uses = session.MemoryUses.ToArray(); calls = session.MemoryToolUses.ToArray(); }
        if (Workspace.Session is { } current)
            foreach (var checkpoint in current.RecoveryCheckpoints.TakeLast(10))
                _memory.Children.Add(Kit.Card(new Expander { Header = "Recovery · " + checkpoint.State,
                    Content = Kit.Selectable(Trex.Core.Runtime.Redactor.Redact("Goal: " + checkpoint.Objective + "\nFrom: " + checkpoint.FailedAgent + "\nNext: " + checkpoint.NextAgent
                        + "\n" + checkpoint.NextAction + "\nObserved files:\n" + string.Join("\n", checkpoint.FileObservations)
                        + "\nEvidence:\n" + string.Join("\n", checkpoint.Evidence)), "small") }));
        if (uses.Length == 0 && calls.Length == 0) { _memory.Children.Add(Kit.Text("No memory was shared with the AI for this task.", "body")); return; }
        foreach (var use in uses.TakeLast(30))
        {
            var items = Kit.Column(6, Kit.Text($"{use.Agent} · {use.Provider} · {use.Task}", "subtitle"),
                Kit.Text($"{use.Context.Items.Count} memory items · about {use.Context.EstimatedTokens} tokens · {use.Context.StaleItems} need a source check", "caption"));
            items.Children.Add(Kit.Text($"Purpose: {RunWords.Intent(use.Context.Intent)} · " +
                (use.Context.Submitted ? "sent to the agent; no confirmation came back" : "prepared, but the record does not say whether it was sent"), "caption"));
            if (use.Context.FallbackReason is { } fallback) items.Children.Add(Kit.Text(fallback, "small"));
            foreach (var group in use.Context.Evidence.GroupBy(e => e.Category))
                items.Children.Add(new Expander { Header = $"{group.Key} · {group.Count()} items · {group.Sum(e => e.Characters)} characters",
                    Content = Kit.Selectable(string.Join('\n', group.Select(e => $"{e.Id} · {e.Source} · {e.State}\n{e.Reason}")), "small") });
            foreach (var hit in use.Context.Items)
                items.Children.Add(new Expander { Header = $"{MemoryWords(hit.Record.Scope.ToString())} · {MemoryWords(hit.Record.Kind.ToString())} · {MemoryWords(hit.Record.Status.ToString())} · {hit.Record.Source.Label}",
                    Content = Kit.Column(5, Kit.Selectable(hit.Record.Content, "body"), Kit.Text(hit.Reason, "small"), Kit.Selectable(System.Text.Json.JsonSerializer.Serialize(hit.Record.Source, Trex.Core.Json.Options), "small")) });
            items.Children.Add(new Expander { Header = "Exact context sent", Content = Kit.Selectable(use.Context.Text, "small") });
            _memory.Children.Add(Kit.Card(items));
        }
        foreach (var call in calls)
            _memory.Children.Add(Kit.Card(new Expander { Header = $"{call.At.ToLocalTime():T} · {call.Agent} · {call.Provider} · {call.Operation}", Content = Kit.Selectable(call.Text, "small") }));
    }

    /// <summary>The memory card names a saved item the way the Memory page does, never by its stored enum name.</summary>
    private static string MemoryWords(string value) => value switch
    {
        "Project" => "this project",
        "Global" => "all projects",
        "NeedsVerification" => "needs verification",
        "Current" => "current",
        "Superseded" => "replaced",
        "Historical" => "old",
        "Temporary" => "temporary",
        "Archived" => "archived",
        "TaskState" => "open work",
        "AgentActivity" => "agent work",
        "BugLesson" => "lesson learned",
        "BusinessRule" => "business rule",
        "DeveloperPreference" => "preference",
        "ReusablePattern" => "reusable pattern",
        "Terminology" => "term",
        _ => value.ToLowerInvariant(),
    };

    public void FocusSearch() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _search.Focus());

    private void RefreshFilters()
    {
        var agentSelection = _agentFilter.SelectedItem as string;
        var agents = new List<string> { "All agents" };
        agents.AddRange(ConversationMessages().SelectMany(message => new[] { message.From, message.To }).Where(name => name.Length > 0).Select(DisplayAgent).Distinct().OrderBy(name => name));
        _agentFilter.ItemsSource = agents;
        _agentFilter.SelectedItem = agentSelection is not null && agents.Contains(agentSelection) ? agentSelection : agents[0];
        var taskSelection = _taskFilter.SelectedItem as string;
        var tasks = new List<string> { "All tasks" };
        tasks.AddRange(Workspace.Tasks.Select(task => TaskLabel(task.Id)));
        _taskFilter.ItemsSource = tasks;
        _taskFilter.SelectedItem = taskSelection is not null && tasks.Contains(taskSelection) ? taskSelection : tasks[0];
    }

    private string TaskLabel(string id) => Workspace.Tasks.FirstOrDefault(task => task.Id == id) is { } task ? $"{Number(id)} {task.Label}" : Number(id);

    private static string Number(string id) => id.StartsWith("task-", StringComparison.Ordinal) && int.TryParse(id[5..], out var n) ? "#" + n : id;

    private bool Matches(AgentMessage message)
    {
        if (_tools.IsChecked != true && message.Type == MessageType.ToolEvent) return false;
        if (_agentFilter.SelectedIndex > 0 && _agentFilter.SelectedItem is string agent && DisplayAgent(message.From) != agent && DisplayAgent(message.To) != agent) return false;
        if (_taskFilter.SelectedIndex > 0 && _taskFilter.SelectedItem is string task && !task.StartsWith(Number(message.TaskId) + " ", StringComparison.Ordinal)) return false;
        if (_typeFilter.SelectedIndex > 0 && Types[_typeFilter.SelectedIndex].Value is { } type && message.Type != type) return false;
        var query = _search.Text?.Trim() ?? "";
        return query.Length == 0 || message.Text.Contains(query, StringComparison.OrdinalIgnoreCase) || message.From.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void ScheduleSearch()
    {
        if (_searchTimer is null)
        {
            _searchTimer = new Avalonia.Threading.DispatcherTimer { Interval = SearchDelay };
            _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ApplyFilter(); };
        }
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    /// <summary>Applies any search still waiting for typing to pause.</summary>
    internal void FlushSearch()
    {
        if (_searchTimer is not { IsEnabled: true }) return;
        _searchTimer.Stop();
        ApplyFilter();
    }

    /// <summary>
    /// Shows the messages that match the filters. Messages that stay visible keep
    /// their cards; only the ones that leave or join the feed change. A full
    /// rebuild is for a change to how cards look, such as showing more text.
    /// </summary>
    private void ApplyFilter(bool rebuild = false)
    {
        _searchTimer?.Stop();
        FilterPasses++;
        var matching = ConversationMessages().Where(Matches).ToList();
        if (rebuild) _visible.Clear();
        SyncInOrder(_visible, matching);
        UpdateCount();
        ScrollToEnd();
    }

    /// <summary>
    /// Makes <paramref name="shown"/> equal to <paramref name="target"/> with the fewest
    /// removals and inserts. Both lists keep the order of the same source, so after
    /// removing what is not wanted the rest is a subsequence of the target.
    /// </summary>
    internal static void SyncInOrder<T>(ObservableCollection<T> shown, IReadOnlyList<T> target) where T : class
    {
        var wanted = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        for (var i = shown.Count - 1; i >= 0; i--) if (!wanted.Contains(shown[i])) shown.RemoveAt(i);
        for (var i = 0; i < target.Count; i++)
            if (i >= shown.Count || !ReferenceEquals(shown[i], target[i])) shown.Insert(i, target[i]);
        // The first target.Count entries now equal the target; anything after them is surplus.
        while (shown.Count > target.Count) shown.RemoveAt(shown.Count - 1);
    }

    private void ScrollToEnd()
    {
        if (_follow.IsChecked != true || _visible.Count == 0) return;
        // After layout, so it also works when the page was not visible while messages arrived.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_visible.Count > 0) _list.ScrollIntoView(_visible[^1]); }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private IEnumerable<AgentMessage> ConversationMessages() => Workspace.Thread.SelectMany(turn => turn.Messages).Concat(Workspace.Messages);

    private void UpdateCount() => _count.Text = !ConversationMessages().Any()
        ? "No messages yet. They appear here as soon as a request starts."
        : $"{_visible.Count} of {ConversationMessages().Count()} messages";

    private void ToggleExpandAll()
    {
        _allExpanded = !_allExpanded;
        _expanded.Clear();
        if (_allExpanded) foreach (var message in _visible) _expanded.Add(message.Id);
        ApplyFilter(rebuild: true);
    }

    private static (string Label, Tone Tone, string Icon) TypeLook(MessageType type) => type switch
    {
        MessageType.Assignment => ("Assignment", Tone.Accent, Icons.Send),
        MessageType.Question => ("Question", Tone.Warning, Icons.Question),
        MessageType.Answer => ("Answer", Tone.Info, Icons.Room),
        MessageType.Result => ("Result", Tone.Success, Icons.Check),
        MessageType.Review => ("Review", Tone.Info, Icons.Search),
        MessageType.Revision => ("Revision", Tone.Warning, Icons.Refresh),
        MessageType.ToolEvent => ("Tool event", Tone.Neutral, Icons.Tool),
        MessageType.System => ("T-Rex", Tone.Neutral, Icons.Info),
        _ => ("Status", Tone.Neutral, Icons.Dot),
    };

    /// <summary>
    /// An assignment's text is the task line, then the brief the executor was handed: its role, the absolute folder and the instructions.
    /// The screen shows the task line and keeps the brief behind Details with the paths redacted, because the conversation is not an executor
    /// log. A message that is one line has no details and is shown as it is.
    /// </summary>
    internal static (string Task, string Details) Brief(string text)
    {
        // A revision request carries T-Rex's own instruction in front of the person's words. The card is attributed to the person, so it shows only
        // what they typed; the instruction they never said does not appear on it.
        var lines = Trex.Core.Sessions.RevisionRequest.PersonsWords(text).Replace("\r\n", "\n").Split('\n');
        var task = lines[0].Trim();
        var details = StripRole(string.Join("\n", lines.Skip(1)).Trim());
        return (task.Length > 0 ? task : text.Trim(), details.Length > 0 ? Trex.Core.Runtime.Redactor.ForReading(details) : "");
    }

    /// <summary>
    /// A brief opens with the executor's role ("ROLE: executor. In ..."). The person is reading a task, not a system prompt, so the role
    /// sentence is dropped and the instruction that follows it is what Details shows.
    /// </summary>
    internal static string StripRole(string text)
    {
        if (!text.StartsWith("ROLE:", StringComparison.OrdinalIgnoreCase)) return text;
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? "" : text[(end + 2)..].Trim();
    }

    private static string Format(AgentMessage message) =>
        $"[{message.At.ToLocalTime():HH:mm:ss}] {message.From}{(message.To.Length > 0 ? " -> " + message.To : "")} ({message.Type}{(message.TaskId.Length > 0 ? ", " + Number(message.TaskId) : "")})\n{message.Text}";

    private Control MessageCard(AgentMessage message)
    {
        var (label, tone, icon) = TypeLook(message.Type);
        if (message.Type == MessageType.ToolEvent)
        {
            // Compact single line for tool events.
            // The grid's last column takes the remaining width so long commands end in an ellipsis instead of overflowing.
            var shown = Trex.Core.Runtime.Redactor.ForReading(message.Text);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = 8 };
            Control[] cells = [Kit.Icon(Icons.Tool, 13, "Text3Brush"), Kit.Text($"{message.At.ToLocalTime():HH:mm:ss}", "caption"), Kit.Text(DisplayAgent(message.From), "caption"), Kit.Text(shown, "small")];
            for (var i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); cells[i].VerticalAlignment = VerticalAlignment.Center; line.Children.Add(cells[i]); }
            ((TextBlock)cells[3]).TextWrapping = TextWrapping.NoWrap;
            ((TextBlock)cells[3]).TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(cells[3], shown);
            return new Border { Padding = new Thickness(48, 3, 8, 3), Child = line, [AutomationProperties.NameProperty] = $"Tool event by {message.From}: {shown}" };
        }
        var expanded = _expanded.Contains(message.Id);
        // An assignment carries the brief the executor was given after its task line: the role, the absolute folder and the instructions.
        // A conversation shows the task; the brief is the executor log, so it sits behind Details with its paths redacted.
        var (task, details) = message.Type is MessageType.Assignment or MessageType.Revision ? Brief(message.Text) : (message.Text, "");
        var long_ = details.Length == 0 && (message.Text.Length > 600 || message.Text.Count(ch => ch == '\n') > 8);
        // Every path that reaches the conversation is written the short way, including text the agent wrote itself: the tester read
        // "Created a1.txt in /home/sandbox/trex-demo containing exactly one line..." and "Verification: Read /home/sandbox/trex-demo/a1.txt".
        var body = details.Length == 0 ? Trex.Core.Runtime.Redactor.ForReading(message.Text) : expanded ? task + "\n" + details : task;
        var text = Kit.Selectable(body, "body");
        if (long_ && !expanded) text.MaxLines = 8;
        var header = Kit.Row(8,
            Kit.Text(DisplayAgent(message.From), "body"),
            message.To.Length > 0 ? Kit.Text("to " + message.To, "small") : null,
            Kit.Badge(label, tone, icon),
            message.TaskId.Length > 0 ? Kit.Badge(Number(message.TaskId), Tone.Neutral) : null,
            Kit.Text(message.At.ToLocalTime().ToString("HH:mm:ss"), "caption"));
        ((TextBlock)header.Children[0]).FontWeight = FontWeight.SemiBold;
        void Toggle() { if (!_expanded.Remove(message.Id)) _expanded.Add(message.Id); ApplyFilter(rebuild: true); }
        var more = details.Length > 0 ? Kit.Button(expanded ? "Hide details" : "Details", Toggle, "link")
            : long_ ? Kit.Button(expanded ? "Show less" : "Show more", Toggle, "link") : null;
        var copy = Kit.IconButton(Icons.Copy, "Copy message", () => _ = Window.CopyAsync(message.Text));
        copy.VerticalAlignment = VerticalAlignment.Top;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(Kit.Avatar(message.From, 32));
        var content = Kit.Column(4, header, text, more);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);
        Grid.SetColumn(copy, 2);
        grid.Children.Add(copy);
        var card = new Border { Padding = new Thickness(12, 10), Margin = new Thickness(0, 4), CornerRadius = new CornerRadius(10), Child = grid };
        card.Res(Border.BackgroundProperty, message.From == "User" ? "AccentSoftBrush" : message.Type == MessageType.System ? "Surface2Brush" : "SurfaceBrush");
        card.BorderThickness = new Thickness(1);
        card.Res(Border.BorderBrushProperty, "BorderBrush");
        // What a screen reader is given is what the card shows, not the brief behind Details.
        AutomationProperties.SetName(card, $"{label} from {message.From}{(message.To.Length > 0 ? " to " + message.To : "")}: {body}");
        return card;
    }

    // ------------------------------------------------------------- task graph

    /// <summary>Live dependency graph: tasks are nodes and lines show what each task unlocks.</summary>
    private bool _graphPending;
    private void ScheduleGraph()
    {
        if (_graphPending) return; _graphPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _graphPending = false; RefreshGraph(); }, TimeSpan.FromMilliseconds(250));
    }

    private string? _graphSession;

    private void RefreshGraph()
    {
        using var perfTiming = PerfDiagnostics.Time("room.graph");
        var session = Workspace.Session;
        if (session is null && Workspace.Project is { } project)
            session = new Session { Id = "nexus-project:" + project.Path, Project = project.Path };
        if (session is null)
        {
            RuntimeGraph.CloseWorkspace(_graph.Content as Control);
            _graphSession = null;
            _graph.Content = Kit.EmptyState(Icons.Graph, "No tasks yet", "Planned tasks and recorded work appear here.");
            return;
        }

        var events = RuntimeEvents.Snapshot(session);
        var selection = Workspace.SelectedRuntimeEventId;
        if (_graphSession == session.Id && _graph.Content is Control graph
            && RuntimeGraph.Update(graph, session, events, Workspace.SelectRuntimeEvent, selection, Workspace.IsRunning))
            return;

        RuntimeGraph.CloseWorkspace(_graph.Content as Control);
        _graphSession = session.Id;
        _graph.Content = RuntimeGraph.Build(session, events, Workspace.SelectRuntimeEvent, selection, live: Workspace.IsRunning,
            graphState: Workspace.ConversationGraphState(session), saveGraphState: Workspace.SaveState, openArtifact: Window.WorkspacePanel.Open,
            loadContext: token => Workspace.LoadNexusContextAsync(session.Project, token));
    }
}
