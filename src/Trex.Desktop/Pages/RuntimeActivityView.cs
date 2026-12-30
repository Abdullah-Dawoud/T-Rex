using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;

namespace Trex.Desktop.Pages;

public enum ActivityDisclosure { Simple, Detailed, Diagnostic }

/// <summary>One bounded session projection for Home, live utilities and historical replay.</summary>
public sealed class RuntimeActivityView : UserControl
{
    private readonly Workspace _workspace;
    private readonly MainWindow _window;
    private readonly bool _compact;
    private readonly ListBox _events = new() { MinHeight = 120, MaxHeight = 380, VerticalAlignment = VerticalAlignment.Top };
    private readonly ObservableCollection<ActivityGroup> _visibleGroups = [];
    private readonly Grid _eventLayer = new();
    private FollowScrollView? _eventFollow;
    private readonly ContentControl _details = new();
    private readonly Dictionary<string, ContentControl> _inlineHosts = [];
    private ContentControl? _attachedHost;
    private readonly ContentControl _body = new() { VerticalContentAlignment = VerticalAlignment.Top };
    private readonly StackPanel _approvals = new() { Spacing = 8 };
    private readonly TextBlock _summary = Kit.Text("", "caption");
    private readonly TextBox _search = new() { PlaceholderText = "Search activity", MinWidth = 100 };
    private string _tab = "Activity";
    private bool _pending;
    private string _key = "";
    /// <summary>How many times this surface did the work instead of skipping an unchanged key.</summary>
    public int FullRefreshes { get; private set; }
    private bool _refreshing;
    private IReadOnlyList<ActivityGroup> _groups = [];
    private bool _raw;
    private readonly Dictionary<string, Button> _tabButtons = new();
    private readonly Grid _filterBar;
    private readonly Grid _layout;
    private readonly ComboBox _disclosurePicker;
    private readonly Control _disclosureHeader;
    private readonly Control _navigation;
    private readonly bool _showNavigation;
    private readonly Action<string>? _openArtifact;
    private readonly bool _productionMonitor;
    private readonly Expander _outputs = new() { Header = "Outputs", IsVisible = false, IsExpanded = true };
    private string _outputKey = "";
    private ActivityDisclosure _disclosure;
    private string _simpleCurrentId = "";
    private bool _graphOverview;
    private Control? _graph;
    private string _graphSession = "";
    private string _graphFilter = "";
    private RuntimeDetailsView? _detailView;
    private string _detailKey = "";
    private bool _inspectorVisible;
    private string _runtimeSession = "";
    private readonly ModelStatusOrbs _modelOrbs;

    public RuntimeActivityView(MainWindow window, bool compact = false, string initialTab = "Activity", bool showNavigation = true, Action<string>? openArtifact = null, bool productionMonitor = false)
    {
        _window = window; _workspace = window.Workspace; _compact = compact; _tab = initialTab; _showNavigation = showNavigation; _openArtifact = openArtifact;
        _productionMonitor = productionMonitor;
        _modelOrbs = new ModelStatusOrbs(_workspace) { IsVisible = !compact && initialTab == "Activity" };
        _disclosure = ActivityDisclosure.Simple;
        Avalonia.Automation.AutomationProperties.SetName(_events, "Activity");
        Avalonia.Automation.AutomationProperties.SetName(_search, "Filter activity");
        _events.ItemTemplate = new FuncDataTemplate<ActivityGroup>((item, _) => item is null ? null : _raw
            ? Kit.Column(3, Row(item), Kit.Text(item.Representative.Kind + " · " + RuntimeEvents.SourceLabel(item.Representative.Source), "caption"))
            : _disclosure == ActivityDisclosure.Simple && item.Id == _simpleCurrentId && item.Representative.Kind is
                RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted or RuntimeEventKind.CommandStarted or RuntimeEventKind.TestStarted or RuntimeEventKind.ToolStarted or RuntimeEventKind.ReviewStarted
                ? Kit.Column(3, Kit.Text("Current action", "caption", "AccentBrush"), Row(item)) : Row(item));
        _events.SelectionChanged += (_, args) => { if (args.Source == _events && !_refreshing && _events.SelectedItem is ActivityGroup selected) _workspace.SelectRuntimeEvent(selected.Representative.Id); };
        _events.ItemsSource = _visibleGroups; _eventLayer.Children.Add(_events);
        _events.LayoutUpdated += (_, _) =>
        {
            if (_eventFollow is not null || _events.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
            _eventFollow = new FollowScrollView(scroll, hostScroll: false); _eventLayer.Children.Add(_eventFollow);
        };
        _search.TextChanged += (_, _) => { _key = ""; Refresh(); };
        var tabs = Kit.Wrap();
        foreach (var name in compact ? new[] { "Activity", "Graph", "Usage" } : new[] { "Activity", "Files", "Agents", "Tools", "Memory", "Usage", "Problems", "Graph" })
        {
            var tabName = name;
            var button = Kit.Button(name, () => SetTab(tabName), "tab");
            _tabButtons[name] = button;
            tabs.Children.Add(button);
        }
        _navigation = tabs;
        _disclosurePicker = new ComboBox { ItemsSource = new[] { "Simple", "Detailed", "Diagnostic" }, SelectedIndex = (int)_disclosure, MinWidth = 126 };
        Avalonia.Automation.AutomationProperties.SetName(_disclosurePicker, "Activity detail level");
        ToolTip.SetTip(_disclosurePicker, "Simple: the main steps. Detailed: the steps with what proved them. Diagnostic: the raw events T-Rex recorded.");
        _disclosurePicker.SelectionChanged += (_, _) =>
        {
            if (_disclosurePicker.SelectedIndex is < 0 or > 2) return;
            _disclosure = (ActivityDisclosure)_disclosurePicker.SelectedIndex;
            _raw = _disclosure == ActivityDisclosure.Diagnostic;
            // Disclosure changes the row template; normal streaming updates retain existing rows.
            _visibleGroups.Clear();
            if (_disclosure == ActivityDisclosure.Simple) _search.Text = "";
            _key = ""; Refresh();
        };
        var disclosureHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        disclosureHeader.Children.Add(Kit.Text("Progress", "small")); Grid.SetColumn(_disclosurePicker, 1); disclosureHeader.Children.Add(_disclosurePicker);
        _disclosureHeader = disclosureHeader;
        var filterBar = _filterBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*") };
        filterBar.Children.Add(_search);
        var layout = _layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto") };
        layout.Children.Add(Kit.Column(8, _modelOrbs, disclosureHeader, tabs, _approvals)); Grid.SetRow(_summary, 1); layout.Children.Add(_summary);
        Grid.SetRow(filterBar, 2); layout.Children.Add(filterBar);
        Grid.SetRow(_body, 3); layout.Children.Add(_body);
        if (_productionMonitor)
        {
            Grid.SetRow(_outputs, 4);
            layout.Children.Add(_outputs);
        }
        // Evidence lives inside its selected row, never in a detached footer.
        Content = layout;
        _workspace.RuntimeChanged += () => Schedule();
        // A session change goes through the same throttle, forced: it is a discrete user action, and the unchanged-key
        // check makes it free when an event refresh already covered it.
        _workspace.SessionChanged += () => Schedule(immediate: true);
        _workspace.ProjectChanged += () => { RuntimeGraph.CloseWorkspace(_graph); _graph = null; _graphSession = ""; _key = ""; Refresh(); };
        _workspace.SettingsChanged += () => { if (_graph is NexusGraphView nexus) nexus.RefreshContext(); };
        _workspace.RuntimeSelectionChanged += () =>
        {
            _inspectorVisible = !string.IsNullOrEmpty(_workspace.SelectedRuntimeEventId);
            SelectionChanged();
        };
        Refresh();
    }

    private void Schedule(bool immediate = false)
    {
        // Leading edge: the first change after a quiet period refreshes at once, and the rest of a burst collapses into
        // one trailing refresh. Both the event stream and a session change come through here.
        var now = DateTimeOffset.UtcNow;
        if (immediate || now - _scheduled >= Interval) { _scheduled = now; Refresh(); return; }
        if (_pending) return; _pending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _pending = false; _scheduled = DateTimeOffset.UtcNow; Refresh(); }, Interval);
    }

    /// <summary>How often this surface is allowed to do the full work.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);
    private DateTimeOffset _scheduled;

    public void Refresh()
    {
        using var perfTiming = PerfDiagnostics.Time("runtime.refresh");
        PerfDiagnostics.Mark("runtime.refresh");
        var session = _workspace.Session;
        var key = $"{session?.Id}|{session?.EventSequence}|{session?.Status}|{session?.Artifacts.Count}|{_tab}|{_search.Text}|{string.Join(',', _workspace.PendingApprovals.Select(item => item.Id))}";
        // The cheap key decides first: a change this surface does not show never pays for the child refreshes below.
        if (_key == key) return; _key = key;
        FullRefreshes++;
        _modelOrbs.IsVisible = !_compact && _tab == "Activity";
        _modelOrbs.Refresh();
        foreach (var pair in _tabButtons) pair.Value.Classes.Set("active", pair.Key == _tab);
        _body.VerticalContentAlignment = _tab is "Graph" or "Activity" ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        _summary.IsVisible = _tab == "Activity";
        // The graph is a canvas: it fills the panel from edge to edge. The rows above it are empty then, and their spacing was a band of nothing.
        _layout.Margin = new Thickness(_compact || _tab == "Graph" ? 0 : 12);
        _layout.RowSpacing = _tab == "Graph" ? 0 : 8;
        _navigation.IsVisible = _showNavigation && (!_compact || _disclosure != ActivityDisclosure.Simple || _tab != "Activity");
        _disclosureHeader.IsVisible = _tab == "Activity";
        _filterBar.IsVisible = _tab is not ("Usage" or "Agents" or "Memory" or "Graph") && (_disclosure != ActivityDisclosure.Simple || _tab != "Activity");
        _approvals.Children.Clear();
        foreach (var approval in _workspace.PendingApprovals.Where(_ => _tab == "Activity"))
        {
            _approvals.Children.Add(PermissionsView.Prompt(_workspace, approval));
        }
        if (session is null)
        {
            if (_tab == "Graph")
            {
                var projectRoot = _workspace.Project?.Path ?? "";
                var projectKey = "nexus-project:" + projectRoot;
                if (_graph is null || _graphSession != projectKey)
                {
                    RuntimeGraph.CloseWorkspace(_graph);
                    _graph = RuntimeGraph.Build(new Session { Id = projectKey, Project = projectRoot }, [], _workspace.SelectRuntimeEvent, "",
                        openArtifact: _openArtifact, loadContext: token => _workspace.LoadNexusContextAsync(projectRoot, token));
                    _graphSession = projectKey;
                }
                _body.Content = _graph; return;
            }
            _outputs.IsVisible = false;
            _outputKey = "";
            RuntimeGraph.CloseWorkspace(_graph);
            _graph = null; _graphSession = ""; _runtimeSession = ""; ClearDetails();
            _visibleGroups.Clear();
            _body.Content = Kit.EmptyState(Icons.Pulse, "Nothing is running", "Plans, memory, files, commands and AI service activity appear here when work starts.");
            _summary.Text = "Ready when you are"; return;
        }
        var conversationChain = _workspace.ConversationGraphTurns(session);
        var conversationRootId = conversationChain[0].Id;
        if (_runtimeSession != session.Id)
        {
            if (_graphSession != conversationRootId) RuntimeGraph.CloseWorkspace(_graph);
            _runtimeSession = session.Id; _visibleGroups.Clear(); _eventFollow?.Reset(); ClearDetails();
            if (_graphSession != conversationRootId) { _graph = null; _graphSession = ""; }
            _inlineHosts.Clear();
        }
        var all = RuntimeEvents.Snapshot(session);
        if (_productionMonitor) UpdateOutputs(session);
        var filter = _filterBar.IsVisible ? _search.Text?.Trim() ?? "" : "";
        bool MatchesSearch(RuntimeEvent item) => filter.Length == 0 || (item.Title + item.Agent + item.Path + item.Detail).Contains(filter, StringComparison.OrdinalIgnoreCase);
        var items = all.Where(item => MatchesTab(item) && MatchesSearch(item)).ToArray();
        var graphTurns = conversationChain.Select(turn =>
        {
            if (turn.Id == session.Id) return (turn, all);
            RuntimeEvent[] retained; lock (turn) retained = turn.Events.ToArray();
            return (turn, retained);
        }).ToArray();
        if (_graph is not null && _graphSession == conversationRootId && _tab != "Graph")
            RuntimeGraph.Update(_graph, session, all, _workspace.SelectRuntimeEvent, _workspace.SelectedRuntimeEventId, _workspace.IsRunning, graphTurns);
        _groups = _raw ? items.Select(item => new ActivityGroup(ActivityProjection.Category(item), item.Kind == RuntimeEventKind.TaskCompleted ? ActivityProjection.OutcomeLabel(item) + " · Result in Home" : item.Title, new[] { item })).ToArray() : ActivityProjection.Build(all.Where(MatchesTab).ToArray()).Where(group => group.Events.Any(MatchesSearch)).ToArray();
        _summary.Text = WorkflowPhase.Label(session, all, _workspace.IsRunning)
            + (_disclosure == ActivityDisclosure.Simple && _tab == "Activity" ? "" : $" · {_groups.Count:N0} activity groups")
            + (session.DroppedEvents > 0 && _disclosure != ActivityDisclosure.Simple ? $" · {session.DroppedEvents:N0} earlier events omitted" : "")
            + (all.Any(item => item.Source == RuntimeEventSource.Synthetic) ? all.All(item => item.Source == RuntimeEventSource.Synthetic) ? " · Demo; no AI ran" : " · Contains demo evidence" : "");
        if (_tab == "Graph")
        {
            var overview = false;
            var graphState = _workspace.ConversationGraphState(session);
            if (_graphSession != conversationRootId || _graphOverview != overview || _graphFilter != filter || _graph is null
                || !RuntimeGraph.Update(_graph, session, items, _workspace.SelectRuntimeEvent, _workspace.SelectedRuntimeEventId, _workspace.IsRunning, graphTurns))
                _graph = RuntimeGraph.Build(session, items, _workspace.SelectRuntimeEvent, _workspace.SelectedRuntimeEventId, overview, _compact, _workspace.IsRunning,
                    graphState, _workspace.SaveState, _openArtifact, graphTurns,
                    token => _workspace.LoadNexusContextAsync(session.Project, token));
            _graphSession = conversationRootId; _graphFilter = filter; _body.Content = _graph;
            _graphOverview = overview;
        }
        else if (_tab == "Usage") _body.Content = Usage(session, all);
        else if (_tab == "Memory") _body.Content = Memory(session, items);
        else if (_tab == "Agents") _body.Content = Agents(session, all);
        else
        {
            _refreshing = true;
            // Context-only provider noise remains available through Raw events and specialist tabs.
            var visible = (_disclosure == ActivityDisclosure.Simple && _tab == "Activity" ? SimpleProgress(_groups)
                : _groups.Where(group => _raw || _tab != "Activity" || group.Events[0].Kind is not (RuntimeEventKind.Status or RuntimeEventKind.UsageUpdated or RuntimeEventKind.TeamSelected))).ToArray();
            _simpleCurrentId = visible.LastOrDefault()?.Id ?? "";
            _events.MinHeight = visible.Length == 0 ? 0 : Math.Min(80, visible.Length * 36);
            _events.MaxHeight = _compact ? 240 : double.PositiveInfinity;
            _events.VerticalAlignment = _compact ? VerticalAlignment.Top : VerticalAlignment.Stretch;
            for (var index = 0; index < visible.Length; index++)
            {
                if (index >= _visibleGroups.Count) _visibleGroups.Add(visible[index]);
                else if (_visibleGroups[index].Title != visible[index].Title || !_visibleGroups[index].Events.SequenceEqual(visible[index].Events)) _visibleGroups[index] = visible[index];
            }
            while (_visibleGroups.Count > visible.Length) _visibleGroups.RemoveAt(_visibleGroups.Count - 1);
            var retainedHosts = visible.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _inlineHosts.Keys.Where(id => !retainedHosts.Contains(id)).ToArray()) _inlineHosts.Remove(id);
            _body.Content = visible.Length > 0 ? _eventLayer : Kit.EmptyState(Icons.Pulse, "No matching activity", "Change the filter, or switch to Diagnostic to see the raw events.");
            _eventFollow?.ContentChanged();
            _refreshing = false;
        }
        SelectionChanged();
    }

    private void UpdateOutputs(Session session)
    {
        var files = ArtifactDelivery.Files(session).Take(20).ToArray();
        var key = session.Id + "\n" + string.Join('\n', files.Select(file => $"{file.Path}|{file.At.UtcTicks}|{file.Sha256}"));
        if (_outputKey == key) return;
        _outputKey = key;
        _outputs.Header = $"Outputs ({files.Length})";
        _outputs.IsVisible = files.Length > 0;
        var links = Kit.Column(4);
        foreach (var file in files)
        {
            var button = Kit.Button(file.Name, () => _openArtifact?.Invoke(file.Path), "link", Icons.File);
            var (previewPath, checksum) = ArtifactDelivery.Thumbnail(file);
            if (Path.IsPathFullyQualified(previewPath))
            {
                var thumbnail = new GraphArtifactThumbnail(new(file.Path, AgentGraphNodeKind.Artifact, file.Name, "", "",
                    file.TaskId, "", "", "", [], ThumbnailPath: previewPath, ThumbnailSha256: checksum));
                links.Children.Add(Kit.Row(6, new Border { Width = 94, Height = 78, Child = thumbnail }, button));
            }
            else links.Children.Add(button);
        }
        _outputs.Content = new ScrollViewer { Content = links, MaxHeight = 180 };
    }

    public void SetTab(string tab)
    {
        if (_tab != tab) ClearDetails();
        _tab = tab; _key = ""; Refresh();
    }

    public void RevealEvidence(string eventId)
    {
        _search.Text = "";
        SetTab("Activity");
        SetDisclosure(ActivityDisclosure.Diagnostic);
        _key = ""; Refresh();
        _workspace.SelectRuntimeEvent(eventId);
    }

    public ActivityDisclosure Disclosure => _disclosure;
    public void SetDisclosure(ActivityDisclosure level) => _disclosurePicker.SelectedIndex = (int)level;

    private IEnumerable<ActivityGroup> SimpleProgress(IReadOnlyList<ActivityGroup> groups)
    {
        var meaningful = groups.Where(group => group.Events[0].Kind is not (RuntimeEventKind.UsageUpdated or RuntimeEventKind.TeamSelected or RuntimeEventKind.RequestStarted or RuntimeEventKind.CommandOutput)
            && (group.Events[0].Kind != RuntimeEventKind.Status || ActivityProjection.IsInitialization(group.Events[0])));
        // The task outcome already heads this panel and appears in Home. It is not another provider incident.
        if (groups.Any(group => group.Events.Any(item => item.Kind == RuntimeEventKind.Error)))
            meaningful = meaningful.Where(group => group.Representative.Kind != RuntimeEventKind.TaskCompleted);
        return _compact ? meaningful.TakeLast(5) : meaningful;
    }

    private bool MatchesTab(RuntimeEvent item) => _tab switch
    {
        "Files" => item.Kind is RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged,
        "Tools" => item.Kind is RuntimeEventKind.SkillUsed or RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.McpCall,
        "Problems" => item.Kind is RuntimeEventKind.Error or RuntimeEventKind.Retry or RuntimeEventKind.ApprovalRequired or RuntimeEventKind.ReviewFinding,
        "Memory" => item.Kind == RuntimeEventKind.MemoryRead,
        _ => true,
    };

    private Control Row(ActivityGroup group)
    {
        var item = group.Representative;
        var attention = item.Kind is RuntimeEventKind.Error or RuntimeEventKind.ReviewFinding || item.ExitCode is > 0
            || item.Kind == RuntimeEventKind.TaskCompleted && ActivityProjection.NeedsAttention(item);
        var symbol = item.Kind switch
        {
            RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged => Icons.File,
            RuntimeEventKind.OutputReady => Icons.Check,
            RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandCompleted or RuntimeEventKind.CommandOutput => Icons.Terminal,
            RuntimeEventKind.MemoryRead => Icons.History,
            RuntimeEventKind.SkillUsed => Icons.Skills,
            RuntimeEventKind.ApprovalRequired or RuntimeEventKind.ApprovalUsed => Icons.Lock,
            RuntimeEventKind.Error or RuntimeEventKind.ReviewFinding => Icons.Alert,
            RuntimeEventKind.TaskCompleted => attention ? Icons.Alert : ActivityProjection.Outcome(item) == ActivityOutcome.Completed ? Icons.Check : Icons.Pulse,
            RuntimeEventKind.TestCompleted => Icons.Check,
            RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted => Icons.Agent,
            RuntimeEventKind.McpCall or RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted => Icons.Tool,
            _ => Icons.Pulse,
        };
        var mark = Kit.Icon(symbol, 18, attention ? "DangerBrush" : "Text2Brush");
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = new Thickness(0, 2, 0, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*,16"), ColumnSpacing = 8, Margin = new Thickness(4, 7) };
        grid.Children.Add(mark);
        var outcome = _raw ? group.State : item.ExitCode is { } exitCode ? exitCode == 0 ? "Completed" : "Failed"
            : item.Kind == RuntimeEventKind.TaskCompleted ? ActivityProjection.OutcomeLabel(item) : item.State;
        var context = string.Join(" · ", new[] { item.Agent, outcome, _disclosure != ActivityDisclosure.Simple && group.Events.Count > 1 ? $"{group.Events.Count} details" : "" }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var title = _raw ? group.Title : ActivityProjection.DisplayTitle(group);
        var content = Kit.Column(4, Kit.Text(title, "small"), context.Length > 0 ? Kit.Text(context, "caption") : null);
        Grid.SetColumn(content, 1); grid.Children.Add(content);
        var chevron = Kit.Icon(Icons.Chevron, 12); Grid.SetColumn(chevron, 2); grid.Children.Add(chevron);
        ToolTip.SetTip(grid, group.Category + " · " + item.At.ToLocalTime().ToString("HH:mm:ss"));
        var disclosure = new Button { Content = grid, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        disclosure.Classes.Add("link");
        Avalonia.Automation.AutomationProperties.SetName(disclosure, "Inspect " + title);
        disclosure.Click += (_, _) =>
        {
            if (_inspectorVisible && group.Events.Any(value => value.Id == _workspace.SelectedRuntimeEventId)) ClearDetails();
            else _workspace.SelectRuntimeEvent(item.Id);
        };
        // Details open to the right of their row behind a thin guide line. Copy is on the row's menu; the detail text itself selects natively.
        var host = new ContentControl();
        var guide = new Border { Margin = new Thickness(11, 0, 4, 8), Padding = new Thickness(14, 0, 0, 0), BorderThickness = new Thickness(1, 0, 0, 0), Child = host, IsVisible = false };
        guide.Res(Border.BorderBrushProperty, "BorderBrush");
        host.PropertyChanged += (_, e) => { if (e.Property == ContentControl.ContentProperty) guide.IsVisible = host.Content is not null; };
        var copyMenu = new ContextMenu();
        var copyTitle = new MenuItem { Header = "Copy title" };
        copyTitle.Click += (_, _) => _ = CopyAsync(title);
        var copyAll = new MenuItem { Header = "Copy title and details" };
        copyAll.Click += (_, _) => _ = CopyAsync(string.Join("\n", new[] { title, context }.Concat(group.Events.Select(value =>
            string.Join("\n", new[] { value.Title, value.Command, value.Detail, value.Stdout, value.Stderr }.Where(text => !string.IsNullOrWhiteSpace(text)))))
            .Where(text => text.Length > 0)));
        copyMenu.Items.Add(copyTitle); copyMenu.Items.Add(copyAll);
        disclosure.ContextMenu = copyMenu;
        disclosure.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.C && e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control)) { e.Handled = true; _ = CopyAsync(title); } };
        _inlineHosts[group.Id] = host;
        if (_inspectorVisible && group.Events.Any(value => value.Id == _workspace.SelectedRuntimeEventId))
        {
            if (_attachedHost is not null) _attachedHost.Content = null;
            host.Content = _details; _attachedHost = host;
        }
        return Kit.Column(0, disclosure, guide);
    }

    private Task CopyAsync(string text) => _window.CopyAsync(Trex.Core.Runtime.Redactor.Redact(text));

    private void SelectionChanged()
    {
        var session = _workspace.Session;
        var selected = session is null ? null : RuntimeEvents.Snapshot(session).FirstOrDefault(item => item.Id == _workspace.SelectedRuntimeEventId);
        if (_tab == "Graph" && _body.Content is Control graph) RuntimeGraph.Select(graph, selected?.Id ?? "");
        if (selected is null) { ClearDetails(); return; }
        if (!_inspectorVisible) return;
        if (_tab == "Graph") { ClearDetails(); return; }
        if (_tab is "Usage" or "Agents" or "Memory" || !_groups.Any(group => group.Events.Any(item => item.Id == selected.Id))) { ClearDetails(); return; }
        var inlineGroup = _groups.FirstOrDefault(item => item.Events.Any(value => value.Id == selected.Id));
        if (inlineGroup is not null && _inlineHosts.TryGetValue(inlineGroup.Id, out var host) && host != _attachedHost)
        {
            if (_attachedHost is not null) _attachedHost.Content = null;
            host.Content = _details; _attachedHost = host;
        }
        if (selected.Kind == RuntimeEventKind.TaskCompleted)
        {
            _detailView = null; _detailKey = "";
            _details.Content = Inspector(Kit.Button("Open the result in Home", () => _window.Navigate("home"), "link"));
            return;
        }
        var group = _groups.FirstOrDefault(item => item.Events.Any(value => value.Id == selected.Id)) ?? new(ActivityProjection.Category(selected.Kind), selected.Title, new[] { selected });
        if (_events.ItemsSource is IEnumerable<ActivityGroup> items && items.Any(item => item.Events.Any(value => value.Id == selected.Id)))
        {
            _refreshing = true; _events.SelectedItem = items.First(item => item.Events.Any(value => value.Id == selected.Id)); _refreshing = false;
        }
        var key = session!.Id + "|" + group.Events[0].Id + "|" + _disclosure;
        if (_detailView is null || key != _detailKey)
        {
            _detailKey = key; _detailView = new RuntimeDetailsView(group, selected, _compact, _workspace.SelectRuntimeEvent, OpenRecordedOperation, _disclosure != ActivityDisclosure.Simple,
                _workspace.Session?.Changes);
            _details.Content = Inspector(_detailView, ActivityProjection.DisplayTitle(group));
        }
        else _detailView.Update(group, selected);
        _attachedHost?.UpdateLayout();
    }

    private Control Inspector(Control content, string title = "")
    {
        var close = Kit.IconButton(Icons.Close, "Close selected evidence", ClearDetails);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        header.Children.Add(Kit.Text(title.Length > 0 ? "Evidence · " + title : "Evidence", "small")); Grid.SetColumn(close, 1); header.Children.Add(close);
        var inline = Kit.Column(6, header, content); inline.Classes.Add("inline-detail"); return inline;
    }

    private void OpenRecordedOperation(RuntimeEvent item)
    {
        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && Trex.Core.Runtime.PreviewPolicy.IsAllowedWebTab(uri))
        {
            _window.WorkspacePanel.OfferWebPreview(uri);
            _window.ShowSurface(WorkspaceSurface.Browser); return;
        }
        if (item.Kind == RuntimeEventKind.FileChanged) { _window.ShowSurface(WorkspaceSurface.Changes); return; }
        var project = _workspace.Project?.Path;
        if (string.IsNullOrWhiteSpace(project) || _workspace.Session is not { } session || !SessionStore.SamePath(session.Project, project)) return;
        try
        {
            var full = Path.GetFullPath(item.Path, project);
            var relative = Path.GetRelativePath(project, full);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative) || !File.Exists(full))
            { _window.Toast("Preview unavailable", "The recorded file is missing or outside this project. Inspect its path before opening it.", ToastKind.Info); return; }
            _window.WorkspacePanel.Open(full);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        { _window.Toast("Preview unavailable", "The provider did not record a valid project file path.", ToastKind.Info); }
    }

    private void ClearDetails()
    {
        _inspectorVisible = false; _details.Content = null; _detailView = null; _detailKey = "";
        if (_attachedHost is not null) _attachedHost.Content = null; _attachedHost = null;
        _refreshing = true;
        try { _events.SelectedItem = null; } finally { _refreshing = false; }
    }

    /// <summary>Only populated fields are rendered; source and execution status never get inferred from prose.</summary>
    public static Control BuildDetails(ActivityGroup group, RuntimeEvent selected, bool compact = false, Action<string>? select = null,
        IReadOnlyList<FileChange>? changes = null)
        => new RuntimeDetailsView(group, selected, compact, select, changes: changes);

    private int _usageScope;
    private readonly HashSet<string> _expandedUsage = [];
    private readonly HashSet<string> _expandedAgents = [];
    private string _usageSessionId = "";
    private string _agentSessionId = "";
    private string? _usageTaskId;
    private Control Usage(Session session, RuntimeEvent[] events)
    {
        if (_usageSessionId != session.Id) { _usageSessionId = session.Id; _expandedUsage.Clear(); _usageTaskId = null; }
        var panel = Kit.Column(10);
        var scope = new ComboBox { ItemsSource = new[] { "Session usage", "Selected task", "Project history", "Team in project", "Sessions started today in project", "Sessions started in last seven days" }, SelectedIndex = _usageScope, HorizontalAlignment = HorizontalAlignment.Stretch };
        Avalonia.Automation.AutomationProperties.SetName(scope, "Usage scope");
        scope.SelectionChanged += (_, _) => { if (scope.SelectedIndex >= 0 && scope.SelectedIndex != _usageScope) { _usageScope = scope.SelectedIndex; _key = ""; Refresh(); } };
        panel.Children.Add(scope);
        UsageContributionSnapshot snapshot;
        if (_usageScope >= 2)
        {
            if (session.Projectless || _workspace.Project is null || !SessionStore.SamePath(session.Project, _workspace.Project.Path))
            {
                panel.Children.Add(Kit.Text("Choose this chat's project to see what it has used.", "small"));
                return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            }
            var since = _usageScope == 4 ? new DateTimeOffset(DateTime.Today, DateTimeOffset.Now.Offset) : _usageScope == 5 ? DateTimeOffset.Now.AddDays(-7) : (DateTimeOffset?)null;
            var summaries = _workspace.Core.Sessions.List(session.Project).ToList();
            // The active session has fresher accounting than its last persisted index entry.
            summaries.RemoveAll(item => item.Id == session.Id);
            summaries.Add(new SessionSummary { Id = session.Id, Project = session.Project, Projectless = session.Projectless, Team = session.Team, CreatedAt = session.CreatedAt, Contributions = UsageLedger.Contributions(session) });
            snapshot = UsageLedger.ProjectContributions(summaries, session.Project, _usageScope == 3 ? session.Team : null, since);
            panel.Children.Add(Kit.Text($"{snapshot.Sessions:N0} chats kept for this project. Older chats do not record which model ran them, so they are left out of the breakdown by model.", "caption"));
        }
        else
        {
            if (_usageScope == 1)
            {
                // The engine appends tasks under the session lock while a run is active; copy them under the same lock.
                TaskItem[] tasks;
                lock (session) tasks = session.Tasks.ToArray();
                if (tasks.Length == 0)
                {
                    panel.Children.Add(Kit.Text("There is no task-by-task record for this. Open the chat to see what it used.", "small"));
                    return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
                }
                if (!tasks.Any(task => task.Id == _usageTaskId)) _usageTaskId = tasks.First().Id;
                var picker = new ComboBox { ItemsSource = tasks.Select(task => task.Label).ToArray(), SelectedIndex = Array.FindIndex(tasks, task => task.Id == _usageTaskId), HorizontalAlignment = HorizontalAlignment.Stretch };
                Avalonia.Automation.AutomationProperties.SetName(picker, "Usage task");
                picker.SelectionChanged += (_, _) => { if (picker.SelectedIndex >= 0 && tasks[picker.SelectedIndex].Id != _usageTaskId) { _usageTaskId = tasks[picker.SelectedIndex].Id; _key = ""; Refresh(); } };
                panel.Children.Add(picker);
            }
            snapshot = UsageLedger.Contributions(session, _usageScope == 1 ? _usageTaskId : null);
        }
        // The panel's own header already says Usage and the control above says which usage, so this section carries no
        // third label saying it again.
        panel.Children.Add(UsageContributionView.Build(snapshot, "", expandedModels: _expandedUsage));
        return new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private Control Agents(Session session, RuntimeEvent[] events)
    {
        if (_agentSessionId != session.Id) { _agentSessionId = session.Id; _expandedAgents.Clear(); }
        return new ScrollViewer { Content = AgentStatusView.Build(session, events, expandedAgents: _expandedAgents), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }
    private static Control Memory(Session session, RuntimeEvent[] events)
    {
        var panel = Kit.Column(10, Kit.Text("What T-Rex remembered", "subtitle"), Kit.Text("This shows what ran. Memory keeps what was learned, and the files in your project are always the final word.", "caption"));
        // The engine records memory uses under the session lock while a run is active; copy them under the same lock.
        MemoryUse[] uses;
        lock (session) uses = session.MemoryUses.TakeLast(12).ToArray();
        foreach (var use in uses)
        {
            panel.Children.Add(Kit.Text($"{use.Agent} · {use.Provider} · {use.Context.Items.Count} selected · {(use.Context.Submitted ? "sent" : "prepared, not sent")}", "small"));
            panel.Children.Add(new Expander { Header = "Sources, scope and verification", Content = Kit.Selectable(use.Context.Text, "small") });
        }
        foreach (var item in events.TakeLast(12)) panel.Children.Add(new Expander { Header = item.Title + " · " + RuntimeEvents.SourceLabel(item.Source), Content = Kit.Selectable(item.Detail, "small") });
        return new ScrollViewer { Content = InlineDisclosure.OneAtATime(panel), MaxHeight = 440 };
    }
}
