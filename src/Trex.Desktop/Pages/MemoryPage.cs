using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>User-owned memory inspector. Store work runs off the UI thread; stale refreshes are discarded.</summary>
public sealed partial class MemoryPage(MainWindow window) : AppPage(window)
{
    private readonly ComboBox _section = new()
    {
        ItemsSource = MemorySectionNames.Order, SelectedIndex = 1, MinWidth = 160,
        ItemTemplate = new FuncDataTemplate<string>((id, _) => id is null ? null : Kit.Text(MemorySectionNames.Label(id), "body")),
    };
    private readonly ComboBox _mode = new() { ItemsSource = Enum.GetValues<MemorySearchMode>(), SelectedItem = MemorySearchMode.Hybrid, MinWidth = 130 };
    private readonly ComboBox _graphKind = new() { ItemsSource = new[] { "All evidence", "Memory", "Code", "Agents", "Conversations", "Git", "Tasks" }, SelectedIndex = 0, MinWidth = 150 };
    private CancellationTokenSource? _job;
    private bool _importing;
    // Hidden until the project list has loaded and there is more than one to choose: a dropdown that is present and
    // says nothing is worse than one that is not there yet.
    private readonly ComboBox _project = new() { MinWidth = 180, MaxWidth = 350, IsVisible = false };
    private readonly TextBlock _projectNote = Kit.Text("", "small");
    /// <summary>Names the project whose memory this page is showing; the header can say no project is open while the page shows one.</summary>
    private readonly TextBlock _scope = Kit.Text("", "small", "Text2Brush");
    private readonly TextBox _query = new() { PlaceholderText = "Search memory, work or imported history", MinWidth = 220 };
    private readonly TextBox _asOf = new() { PlaceholderText = "e.g. 2026-01-15T12:30:00Z", Width = 260, IsVisible = false, MaxLength = 40 };
    // A date filter takes a date the way a person writes one; no format is required.
    private readonly TextBox _since = new() { PlaceholderText = "From (any date)", Width = 170 };
    private readonly TextBox _until = new() { PlaceholderText = "Through (any date)", Width = 170 };
    private readonly ComboBox _eventKind = new() { ItemsSource = new[] { "All events", "recorded", "verified", "superseded", "archived", "agent_activity", "imported" }, SelectedIndex = 0, MinWidth = 150 };
    private Control? _timelineFilters;
    private readonly StackPanel _list = Kit.Column(8);
    private readonly ContentControl _detail = new();
    private readonly SectionExpansion _sections = new();
    private Control? _detailAnchor;
    private Control? _detailButton;
    private int _detailRequestRevision;
    private bool _loadingSourceDetail;
    private Control? _inspector;
    private readonly TextBlock _status = Kit.Text("", "caption");
    // Kept apart from the status line, which every reload overwrites: this is the only copy of where the undo backup is.
    private readonly ContentControl _restoreNotice = new() { IsVisible = false };

    internal Control RestoreNotice => _restoreNotice;

    internal void ShowRestoreNotice(string safetyBackup)
    {
        var text = Kit.Selectable("Memory restored. The previous memory is saved in this safety backup: " + safetyBackup, "small");
        _restoreNotice.Content = Kit.Card(Kit.Column(6, text, Kit.Row(8, Kit.Button("Dismiss", () => { _restoreNotice.IsVisible = false; _restoreNotice.Content = null; }, "subtle"))), 12);
        _restoreNotice.IsVisible = true;
    }
    private readonly TextBlock _diagnostics = Kit.Text("", "caption");
    private IReadOnlyList<MemoryProject> _projects = [];
    private int _refresh;
    private bool _loadingProjects;
    private int _projectsRevision;
    private string? _requestedProject;
    private Grid? _columns;
    private MemoryFactsView? _facts;
    private Action? _showTechnical;
    /// <summary>Opens the "Activity &amp; Technical Details" tab (used by tests and by deep links to sources and attention items).</summary>
    internal void ShowTechnical() => _showTechnical?.Invoke();
    private double _pageWidth = 1200;
    /// <summary>
    /// Reads a day the way a person writes one: any date format the machine understands, so nobody has to be told a
    /// pattern. An empty box means that end of the range is open.
    /// </summary>
    internal static DateTime? ParseDay(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTime.TryParse(text, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.None, out var day)
            || DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out day)
            ? day.Date : null;
    }

    /// <summary>
    /// The span a picked pair of dates covers: from the start of the first day to the end of the last one, so choosing
    /// the same day twice still includes that day.
    /// </summary>
    internal static (DateTimeOffset? Since, DateTimeOffset? Until) DateRange(DateTime? since, DateTime? until) =>
        (since is { } start ? new DateTimeOffset(start.Date) : null,
         until is { } end ? new DateTimeOffset(end.Date.AddDays(1)) : null);

    public override string Id => "memory";
    public override string Title => "Memory";
    public override string Icon => Icons.MemoryChip;
    private MemoryStore Store => Workspace.Core.Memory;
    private MemoryProject? SelectedProject => _project.SelectedIndex >= 0 && _project.SelectedIndex < _projects.Count ? _projects[_project.SelectedIndex] : null;
    private MemoryGrant Grant => MemoryGrant.User(SelectedProject?.Id ?? "");

    protected override Control Build()
    {
        AutomationProperties.SetName(_section, "Memory section");
        AutomationProperties.SetName(_mode, "Memory search mode"); AutomationProperties.SetName(_graphKind, "Filter the code graph");
        _mode.SelectionChanged += (_, _) => Refresh(); _graphKind.SelectionChanged += (_, _) => Refresh();
        AutomationProperties.SetName(_project, "Memory project");
        AutomationProperties.SetName(_query, "Search memory");
        AutomationProperties.SetName(_asOf, "Show memory as it was at this time");
        _asOf.TextChanged += (_, _) => Refresh();
        AutomationProperties.SetName(_since, "Timeline start date"); AutomationProperties.SetName(_until, "Timeline end date"); AutomationProperties.SetName(_eventKind, "Timeline event type");
        _since.TextChanged += (_, _) => Refresh(); _until.TextChanged += (_, _) => Refresh(); _eventKind.SelectionChanged += (_, _) => Refresh();
        _section.SelectionChanged += (_, _) => Refresh();
        _project.SelectionChanged += (_, _) => { if (!_loadingProjects) Refresh(); };
        _query.TextChanged += (_, _) => Refresh();
        Workspace.ProjectChanged += () => { _requestedProject = null; LoadProjects(); };
        // SessionChanged fires constantly while an agent works. The list is replaced in place by a throttled refresh, and the open
        // record stays open; the user's selected memory project is kept instead of reloading the active workspace project.
        Workspace.SessionChanged += RefreshSoon;
        var grid = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 16 };
        _columns = grid;
        _inspector = Kit.Column(6,
            Kit.Button("Close memory details", CloseMemoryDetails, "link"),
            new ScrollViewer { Content = _detail, MaxHeight = 460,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        _inspector.Margin = new Thickness(8, 4, 0, 10);
        _inspector.VerticalAlignment = VerticalAlignment.Top;
        _detail.PropertyChanged += (_, e) =>
        {
            if (e.Property != ContentControl.ContentProperty) return;
            if (!_loadingSourceDetail) _detailRequestRevision++;
            if (_detail.Content is Border border && border.Classes.Contains("card"))
            { border.Classes.Remove("card"); border.Padding = new Thickness(0); }
            LayoutColumns();
        };
        _list.AddHandler(Button.ClickEvent, (_, e) =>
        {
            Control? anchor = e.Source as Control;
            while (anchor is not null && anchor.Parent != _list)
            {
                if (anchor == _inspector) return;
                anchor = anchor.Parent as Control;
            }
            if (anchor is not null && anchor != _inspector)
            {
                if (e.Source == _detailButton && _detail.Content is not null) CloseMemoryDetails();
                else { _detailAnchor = anchor; _detailButton = e.Source as Control; LayoutColumns(); }
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        grid.Children.Add(_list);
        _timelineFilters = Kit.Wrap(_since, _until, _eventKind);
        var advanced = new Expander { Header = "Advanced · search, graph and maintenance", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Kit.Column(8, Kit.Wrap(_mode, _graphKind, Kit.Button("Refresh", Refresh, "subtle", Icons.Refresh),
                Kit.Button("Export a copy", () => _ = Guard(ExportAsync), "", null, "Saves a readable file of the memory in the section you chose. It cannot be restored from."),
                Kit.Button("Back up everything", () => _ = Guard(BackupAsync), "", null, "Saves the whole memory database. You can restore from it.")), _diagnostics) };
        var technical = Kit.Column(14,
            Kit.Text("Where each memory came from, what was imported, and what agents actually did. Most people never need this.", "small", "Text2Brush"),
            Kit.Wrap(_query, Kit.Button("Add a memory", () => _ = Guard(() => EditAsync(null)), "primary", Icons.Plus),
                Kit.Button("Import AI history", () => _ = Guard(ImportAsync), "", Icons.Download),
                Kit.Button("Capture from AI", () => _ = Guard(CaptureAsync))),
            // One control for the section: the picker. The six buttons that set the same picker were a second copy of it.
            Kit.Wrap(Kit.Text("Section", "small", "Text2Brush"), _section),
            _timelineFilters, _asOf, _restoreNotice, _status, grid, advanced);
        _facts = new MemoryFactsView(Window, () => Store, () => Grant);
        var factsView = _facts.Build();
        var host = new ContentControl { Content = factsView };
        var rememberTab = Kit.Button("What T-Rex remembers", () => { }, "tab");
        var detailsTab = Kit.Button("Sources and records", () => { }, "tab");
        void ShowTab(bool facts)
        {
            host.Content = facts ? factsView : technical;
            rememberTab.Classes.Set("active", facts); detailsTab.Classes.Set("active", !facts);
            if (facts) _facts.Reload();
        }
        rememberTab.Click += (_, _) => ShowTab(true);
        detailsTab.Click += (_, _) => ShowTab(false);
        AutomationProperties.SetName(rememberTab, "What T-Rex remembers"); AutomationProperties.SetName(detailsTab, "Sources and records");
        ShowTab(true);
        _showTechnical = () => ShowTab(false);
        // A conflict the person can see on their own tab leads to the tab that can act on it.
        _facts.Review = () => { _section.SelectedItem = "Attention"; _showTechnical(); };
        var page = Kit.Page(Kit.Column(14,
            Kit.PageHeader("Memory", "What T-Rex remembers about you and your projects. You are in control: add, edit, pin or delete anything."),
            _project, _projectNote, Kit.Row(6, rememberTab, detailsTab), _scope, host), 1400);
        DragDrop.SetAllowDrop(page, true);
        page.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && _job is null ? DragDropEffects.Copy : DragDropEffects.None);
        page.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            if (files.Length == 1) _ = Guard(() => ImportPathAsync(files[0]));
            else _status.Text = "Drop one AI export at a time.";
            e.Handled = true;
        });
        page.SizeChanged += (_, e) =>
        {
            _pageWidth = e.NewSize.Width;
            LayoutColumns();
        };
        LoadProjects();
        return page;
    }

    public override void OnShown() => LoadProjects();
    public void ShowAttention(string? projectId = null)
    { _requestedProject = projectId; _section.SelectedItem = "Attention"; ShowTechnical(); LoadProjects(); }

    private async void LoadProjects()
    {
        var revision = ++_projectsRevision;
        try
        {
            var active = Workspace.Project?.Path;
            var requested = _requestedProject;
            var projects = await Task.Run(() => { if (active is not null) Store.Project(active); return Store.Projects(); });
            if (revision != _projectsRevision) return;
            _projects = projects;
            _loadingProjects = true;
            _project.ItemsSource = _projects.Select(p => _projects.Count(other => other.Name == p.Name) > 1
                ? Kit.ProjectName(p.Name) + " · " + Trex.Core.Runtime.Redactor.ForReading(p.Path) : Kit.ProjectName(p.Name)).ToList();
            _project.SelectedIndex = requested is not null ? _projects.ToList().FindIndex(p => p.Id == requested)
                : active is null ? (_projects.Count > 0 ? 0 : -1) : _projects.ToList().FindIndex(p => Trex.Core.Sessions.SessionStore.SamePath(p.Path, active));
            // An empty dropdown at the top of the page reads as a broken control, so it only appears when there is a choice to make,
            // or when this page is showing a project the header does not: then it is the way to change what the page shows.
            var shown = _project.SelectedIndex >= 0 && _project.SelectedIndex < _projects.Count ? _projects[_project.SelectedIndex] : null;
            var openPath = Workspace.Project?.Path ?? "";
            var openName = openPath.Length == 0 ? "" : _projects.FirstOrDefault(item => Trex.Core.Sessions.SessionStore.SamePath(item.Path, openPath))?.Name ?? "";
            _scope.Text = ScopeNote(Kit.ProjectName(shown?.Name ?? ""), Kit.ProjectName(openName));
            _scope.IsVisible = _scope.Text.Length > 0;
            _scope.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            _project.IsVisible = ShowProjectChooser(_projects.Count, shown is not null && !Trex.Core.Sessions.SessionStore.SamePath(shown.Path, openPath));
            _projectNote.Text = ProjectNote(Workspace.Project is not null);
            _projectNote.IsVisible = _projectNote.Text.Length > 0;
            _projectNote.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            _loadingProjects = false;
            Refresh();
        }
        catch (Exception ex) { _loadingProjects = false; _status.Text = "Memory unavailable: " + Trex.Core.Runtime.Redactor.Redact(ex.Message); }
    }

    /// <summary>The chooser is shown when there is more than one project to choose between, or when the page shows a project the header does not.</summary>
    internal static bool ShowProjectChooser(int projects, bool headerShowsAnother = false) => projects > 1 || (projects > 0 && headerShowsAnother);

    /// <summary>
    /// Which project's memory this page is showing, in the page. The header reads "No project" while this page can show a
    /// named project's memory, and memory is what the agents act on, so the name and the way to change it belong here.
    /// </summary>
    internal static string ScopeNote(string shown, string open) => shown.Length == 0
        ? "Showing memory kept outside projects."
        : open.Length == 0
            ? "Showing " + shown + "'s saved memory. No project is open in the header, so this page shows that project, not outside memory."
            : open == shown ? "Showing " + shown + "'s saved memory."
            : "Showing " + shown + "'s saved memory. The project open in the header is " + open + "; the picker above changes which one this page shows.";

    /// <summary>Two lines instead of an empty dropdown when no project is open: where memory is kept now, and what opening a project does to it.</summary>
    internal const string NoProjectNote = "Memory kept outside projects.\nOpen a project and this page shows that project's memory. What you kept here stays, and comes back when no project is open.";
    internal static string ProjectNote(bool hasProject) => hasProject ? "" : NoProjectNote;

    private bool _refreshPending;

    /// <summary>At most one in-place refresh a second for session events; the list is never blanked while it waits.</summary>
    private void RefreshSoon()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _refreshPending = false; RefreshList(keepDetail: true); }, TimeSpan.FromMilliseconds(900));
    }

    private void Refresh() => RefreshList(keepDetail: false);

    /// <param name="keepDetail">True for a background refresh: the open record stays open and the list is replaced when the new one is ready.</param>
    private async void RefreshList(bool keepDetail)
    {
        _facts?.Reload();
        LayoutColumns();
        var revision = ++_refresh;
        if (!keepDetail) { _detailRequestRevision++; _detailButton = null; _detailAnchor = null; }
        var section = _section.SelectedItem as string ?? "Overview";
        _asOf.IsVisible = section == "Past state";
        if (_timelineFilters is not null) _timelineFilters.IsVisible = section == "Timeline";
        var query = _query.Text ?? "";
        var mode = _mode.SelectedItem is MemorySearchMode selectedMode ? selectedMode : MemorySearchMode.Hybrid;
        _graphKind.IsVisible = section == "Knowledge Graph";
        var graphKind = _graphKind.SelectedItem as string ?? "All evidence";
        var projectRoot = SelectedProject?.Path ?? "";
        var (since, until) = DateRange(ParseDay(_since.Text), ParseDay(_until.Text));
        var eventKind = _eventKind.SelectedIndex > 0 ? _eventKind.SelectedItem as string : null;
        var grant = Grant;
        if (!keepDetail) _detail.Content = null;
        if (grant.ProjectId.Length == 0 && section != "Global") { _list.Children.Clear(); _list.Children.Add(Kit.Text("Open a project to keep memory for it. Each project keeps its own.", "body")); return; }
        try
        {
            await Task.Delay(180);
            if (revision != _refresh) return;
            var scoped = section == "Global" ? grant with { ReadProject = false } : grant with { ReadGlobal = false };
            if (section == "Past state")
            {
                _list.Children.Clear();
                _status.Text = "Enter a timestamp with a timezone to see retained project knowledge from that point in time.";
                if (!MemoryTools.TryParseAsOf(_asOf.Text ?? "", out var asOf)) return;
                var hits = await Task.Run(() =>
                {
                    var guard = new MemorySourceGuard(Store, scoped, projectRoot);
                    return Store.SearchAsOf(scoped, query, asOf, 60).Select(guard.Check).ToArray();
                });
                if (revision != _refresh) return;
                _status.Text = $"Project memory at {asOf:yyyy-MM-dd HH:mm:ss zzz} · Source checks reflect the current files.";
                if (hits.Length == 0) _list.Children.Add(Kit.Text("Nothing saved then matched.", "body"));
                foreach (var hit in hits)
                    _list.Children.Add(Kit.Card(Kit.Column(5, Kit.Text(hit.Record.Content, "body"),
                        Kit.Text($"{KindText(hit.Record.Kind)} · {hit.Record.Source.Label} · {hit.Record.Source.Reference}", "small"),
                        Kit.Text($"Recorded {hit.Record.CreatedAt.ToLocalTime():g} · {hit.Reason}", "caption"))));
                return;
            }
            var snapshot = await Task.Run(async () =>
            {
                var advanced = await Store.SearchAdvancedAsync(scoped, query, mode, 60);
                var records = section is "Decisions" or "Knowledge Graph" or "Projects" or "Archived" ? Store.Search(scoped, query, 100, includeHistory: true) : advanced.Hits;
                var sourceGuard = new MemorySourceGuard(Store, scoped, projectRoot);
                var sourceStates = section is "Projects" or "Decisions" or "Attention"
                    ? records.ToDictionary(hit => hit.Record.Id, hit => sourceGuard.Check(hit.Record).State)
                    : new Dictionary<string, string>();
                var activity = section is "Overview" or "Search" or "Projects" ? Store.Activities(grant, query, 12) : [];
                var sources = section is "Sources" or "Search" ? new MemoryIngestion(Store).Search(grant, query, 30) : [];
                var events = section == "Timeline" ? Store.Timeline(grant, 100, since, until, eventKind, query) : [];
                var graph = section == "Knowledge Graph" ? await new MemoryGraphBuilder(Store).BuildAsync(scoped, query) : new MemoryGraph([], []);
                var conflicts = section is "Decisions" or "Attention" or "Projects" ? Store.Conflicts(scoped, query) : [];
                var code = section == "Code" ? await new MemoryCodeIndex(Store).SearchAsync(grant, projectRoot, query, 24) : [];
                var candidates = section is "Candidates" or "Attention" ? new MemoryIntelligence(Store).Candidates(grant) : [];
                var registrations = section == "Sources" ? new MemorySourceRegistry(Store).List(grant) : [];
                var graphHits = scoped.ReadProject && section is ("Search" or "Code" or "Projects")
                    ? SearchProjectGraph(projectRoot, query) : [];
                return (records, activity, sources, events, graph, conflicts, advanced, code, candidates, registrations, sourceStates, graphHits);
            });
            if (revision != _refresh) return;
            _list.Children.Clear();
            _diagnostics.Text = $"Local data · {snapshot.advanced.EffectiveMode} · " + (snapshot.advanced.FallbackReason ?? "Experimental local semantic relevance; verify current sources.");
            _status.Text = section switch { "Sources" => "Imported history stays local and unverified. Drop an export here to preview it.",
                "Attention" => "Review suggestions and possible conflicts. Nothing is resolved automatically.",
                "Global" => "Global knowledge is reusable across projects only with permission.", _ => "Saved on this computer · current source and tests take priority." };
            if (section == "Sources" && SelectedProject is { } destination)
            {
                _list.Children.Add(Kit.Wrap(Kit.Button("Add a source", () => _ = Guard(async () => { await new MemorySourcesFlow(Window, destination).AddAsync(); Refresh(); })),
                    Kit.Button("Capture from AI", () => _ = Guard(CaptureAsync))));
                _list.Children.Add(Kit.Text("Sources are read only when you ask. Cloud apps use files you export yourself. T-Rex does not poll them or read your sign-ins.", "small"));
                foreach (var registration in snapshot.registrations)
                    _list.Children.Add(Kit.Card(Kit.Column(6, Kit.Text(registration.Provider + " · " + registration.Label, "subtitle"),
                        Kit.Text(registration.Coverage, "small"), Kit.Text(registration.Status + " · " + (registration.LastSync?.ToLocalTime().ToString("g") ?? "Never synced"), "caption"),
                        Kit.Wrap(Kit.Button("Sync · preview changes", () => _ = Guard(async () => { await new MemorySourcesFlow(Window, destination).SyncAsync(registration); Refresh(); })),
                            Kit.Button("Disconnect", () => _ = Guard(async () => { if (await ConfirmAsync("Disconnect source?", "Future reads stop. What was already imported stays where it is; delete it separately if you want it gone.", "Disconnect")) { await Task.Run(() => new MemorySourceRegistry(Store).Disconnect(grant, registration.Id)); Refresh(); } }))))));
            }
            if (section == "Overview")
            {
                _list.Children.Add(Kit.Text("Memory for the current task lasts until it ends. Project memory is kept on purpose. Global memory is reused everywhere.", "body"));
                _list.Children.Add(PrivacyControls());
                _list.Children.Add(Kit.Wrap(Kit.Button("Import T-Rex chats", () => _ = Guard(ImportSessionsAsync)),
                    Kit.Button("Copy task handoff", () => _ = Guard(async () =>
                    {
                        var project = SelectedProject ?? throw new InvalidOperationException("Select a project.");
                        var session = Workspace.Session;
                        var taskGrant = Grant;
                        var goal = session is not null && Trex.Core.Sessions.SessionStore.SamePath(session.Project, project.Path) ? session.Request : query;
                        var handoff = await Task.Run(() => new MemoryContextEngine(Store).HandoffAsync(taskGrant, goal, project.Path));
                        await Window.CopyAsync(handoff);
                    })),
                    Kit.Button("Rebuild indexes", () => _ = Guard(async () => { await Task.Run(Store.RebuildIndexes); Refresh(); })),
                    Kit.Button("Choose the local search model", () => _ = Guard(ChooseBundleAsync)),
                    Kit.Button("Build the search index", () => _ = Guard(() => RunIndexAsync(false))),
                    Kit.Button("Index the project's code", () => _ = Guard(() => RunIndexAsync(true))),
                    Kit.Button("Cancel indexing", () => _job?.Cancel()),
                    Kit.Button("Restore backup", () => _ = Guard(RestoreAsync)),
                    Kit.Button("Delete project memory", () => _ = Guard(DeleteProjectAsync), "danger")));
                _list.Children.Add(Kit.Text("Recent relevant agent work", "subtitle"));
            }
            if (section == "Projects")
                RenderProjectKnowledge(snapshot.records, snapshot.activity, snapshot.conflicts, snapshot.sourceStates);
            else if (section == "Knowledge Graph")
            {
                bool Visible(MemoryGraphNode node) => graphKind switch
                { "Code" => node.Kind is "file" or "code", "Agents" => node.Kind == "agent", "Conversations" => node.Kind == "conversation", "Git" => node.Kind is "git" or "commit", "Tasks" => node.Kind == "task", "Memory" => node.Record is not null, _ => true };
                var nodes = snapshot.graph.Nodes.Where(n => n.Kind == "project" || Visible(n)).ToArray(); var ids = nodes.Select(n => n.Id).ToHashSet();
                _list.Children.Add(Graph(new(nodes, snapshot.graph.Edges.Where(e => ids.Contains(e.From) && ids.Contains(e.To)).ToArray())));
            }
            else if (section == "Code")
                foreach (var symbol in snapshot.code)
                    _list.Children.Add(Kit.Button($"{symbol.Kind} · {symbol.Name} · {symbol.Path}:{symbol.Line}", () => _detail.Content = Kit.Card(Kit.Column(8,
                        Kit.Text("Matches the current file · checked for structure only", "subtitle"), Kit.Selectable(JsonSerializer.Serialize(symbol, Json.Options)),
                        Kit.Text("Read the current file before editing. This does not map every call in the project."))), "subtle"));
            else if (section is "Candidates" or "Attention")
                foreach (var candidate in snapshot.candidates.Where(c => section != "Attention" || c.State == "pending"))
                    _list.Children.Add(Kit.Card(Kit.Column(6, Kit.Text(KindText(candidate.Kind) + " · " + CandidateStateText(candidate.State), "caption"), Kit.Selectable(candidate.Content),
                        Kit.Text("Unverified imported evidence · message " + candidate.MessageId, "small"), Kit.Wrap(
                            Kit.Button("Accept unverified", () => _ = Guard(async () => { if (await ConfirmAsync("Accept candidate?", "This creates unverified project memory. Current-source verification is still required.", "Accept")) { await Task.Run(() => new MemoryIntelligence(Store).Review(grant, candidate.Id, true)); Refresh(); } })),
                            Kit.Button("Reject", () => _ = Guard(async () => { await Task.Run(() => new MemoryIntelligence(Store).Review(grant, candidate.Id, false)); Refresh(); }))))));
            else if (section != "Overview" && section != "Timeline" && section != "Sources")
                foreach (var hit in snapshot.records.Where(h => (section != "Decisions" || h.Record.Kind == MemoryKind.Decision) && (section != "Archived" || h.Record.Status == MemoryStatus.Archived)))
                    _list.Children.Add(RecordRow(snapshot.sourceStates.GetValueOrDefault(hit.Record.Id),
                        Kit.Button(Kit.Excerpt(hit.Record.Content, 90), () => Inspect(hit.Record, hit.Reason), "subtle")));
            foreach (var conflict in snapshot.conflicts.Where(_ => section != "Projects"))
                _list.Children.Add(Kit.Card(Kit.Column(6, Kit.Text("Potential architecture conflict", "subtitle"), Kit.Text(conflict.Reason, "small"),
                    RecordRow(snapshot.sourceStates.GetValueOrDefault(conflict.A.Id),
                        Kit.Button($"{conflict.A.UpdatedAt:d} · {Kit.Excerpt(conflict.A.Content, 60)}", () => Inspect(conflict.A, conflict.Reason))),
                    RecordRow(snapshot.sourceStates.GetValueOrDefault(conflict.B.Id),
                        Kit.Button($"{conflict.B.UpdatedAt:d} · {Kit.Excerpt(conflict.B.Content, 60)}", () => Inspect(conflict.B, conflict.Reason))))));
            if (section == "Attention")
                foreach (var hit in snapshot.records.Where(h => h.Record.Status == MemoryStatus.NeedsVerification))
                    _list.Children.Add(RecordRow(snapshot.sourceStates.GetValueOrDefault(hit.Record.Id),
                        Kit.Button("Needs verification · " + Kit.Excerpt(hit.Record.Content, 90), () => Inspect(hit.Record, "This knowledge has not been verified against current evidence."), "subtle")));
            foreach (var activity in snapshot.activity.Where(_ => section != "Projects"))
                _list.Children.Add(Kit.Button(activity.Agent + " · " + activity.Task, () => _detail.Content = Kit.Card(Kit.Selectable(JsonSerializer.Serialize(activity, Json.Options), "small")), "subtle"));
            foreach (var source in snapshot.sources)
                _list.Children.Add(Kit.Button(source.Provider + " · " + source.Title, () => InspectSource(source.Id), "subtle"));
            foreach (var entry in snapshot.events.Where(e => query.Length == 0 || (e.Text + " " + e.Kind + " " + e.Source).Contains(query, StringComparison.OrdinalIgnoreCase)))
                _list.Children.Add(Kit.Card(Kit.Column(5, Kit.Text($"{entry.At.ToLocalTime():g} · {entry.Kind}", "caption"), Kit.Text(entry.Text), Kit.Text("Source: " + entry.Source, "caption"))));
            if (_list.Children.Count == 0) _list.Children.Add(Kit.EmptyState(Icons.Search, "No matching memory", "Record useful knowledge or import history. Nothing is invented or promoted automatically."));
            if (section == "Projects") _list.Children.Add(_sections.Build(projectRoot + "/privacy", "Permissions · what AI may remember and share", PrivacyControls()));
            if (snapshot.graphHits.Count > 0)
            {
                _list.Children.Add(Kit.Text("Code relationships · Graphify", "subtitle"));
                foreach (var hit in snapshot.graphHits)
                    _list.Children.Add(Kit.SettingRow(hit.Label, hit.File + " " + hit.Location, Kit.Text("Source lead", "caption")));
            }
            if (keepDetail) LayoutColumns(); // The rebuilt list drops an inline detail panel; put it back.
        }
        catch (Exception ex) { if (revision == _refresh) _status.Text = "Memory unavailable: " + Trex.Core.Runtime.Redactor.Redact(ex.Message); }
    }

    /// <summary>A row that keeps its own mark: a record whose source no longer matches says so here too.</summary>
    private static Control RecordRow(string? sourceState, Control row) =>
        MemoryFactsView.SourceStateBadge(sourceState) is { } mark ? Kit.Row(6, mark, row) : row;

    private void CloseMemoryDetails() { _detailRequestRevision++; _detailButton = null; _detail.Content = null; }

    private void LayoutColumns()
    {
        if (_columns is null || _inspector is null) return;
        _columns.Children.Remove(_inspector);
        _list.Children.Remove(_inspector);
        _columns.RowDefinitions = new("Auto");
        var inline = _pageWidth < 900;
        _columns.ColumnDefinitions = new(_detail.Content is null || inline ? "*" : "*,*");
        if (_detail.Content is null) return;
        if (inline)
        {
            var index = _detailAnchor is not null ? _list.Children.IndexOf(_detailAnchor) : -1;
            _list.Children.Insert(index < 0 ? 0 : index + 1, _inspector);
        }
        else
        {
            Grid.SetColumn(_inspector, 1); Grid.SetRow(_inspector, 0);
            _columns.Children.Add(_inspector);
        }
        _inspector.UpdateLayout();
    }

    private Control PrivacyControls()
    {
        var profile = Workspace.Project;
        if (profile is null || SelectedProject is not { } selected || !Trex.Core.Sessions.SessionStore.SamePath(selected.Path, profile.Path))
            return Kit.Text("Open this project to change agent memory permissions. Inspecting memory here sends nothing to an agent.", "small");
        Control Toggle(string label, bool value, Action<bool> save)
        {
            var toggle = new ToggleSwitch { IsChecked = value, OnContent = "On", OffContent = "Off" };
            AutomationProperties.SetName(toggle, label);
            toggle.IsCheckedChanged += (_, _) => { save(toggle.IsChecked == true); Workspace.SaveProject(profile); };
            return Kit.SettingRow(label, null, toggle);
        }
        return Kit.Card(Kit.Column(8,
            Toggle("Use project memory and record agent activity", profile.MemoryEnabled, b => profile.MemoryEnabled = b),
            Toggle("Share retrieved memory with selected cloud agents", profile.MemoryShareWithCloud, b => profile.MemoryShareWithCloud = b),
            Toggle("Allow agents to read global memory", profile.MemoryReadGlobal, b => profile.MemoryReadGlobal = b),
            Toggle("Allow agents to read imported history", profile.MemoryReadImports, b => profile.MemoryReadImports = b),
            Toggle("Allow agents to read code index", profile.MemoryReadCode, b => profile.MemoryReadCode = b),
            Toggle("Allow agent memory writes (each call asks)", profile.MemoryAllowAgentWrites, b => profile.MemoryAllowAgentWrites = b),
            Kit.Text("Live work shows the exact context and destination. These permissions apply to the next request.", "caption")));
    }

    /// <summary>
    /// What a person can act on about where a record came from. The source's fingerprint is never printed: it is a 64-character internal value that
    /// tells a person nothing they can use, and Verify is what checks it.
    /// </summary>
    internal static IReadOnlyList<string> ProvenanceLines(MemorySource source) =>
    new[]
    {
        "Type: " + source.Type,
        source.Hash is { Length: > 0 } ? "T-Rex checks this source's fingerprint when you press Verify, so a changed file cannot pass as the same source." : "",
        source.Available ? "Source is available" : "Original source is unavailable",
    }.Where(line => line.Length > 0).ToArray();

    private void Inspect(MemoryRecord item, string reason)
    {
        var itemGrant = Grant;
        var root = SelectedProject?.Path ?? "";
        var controls = Kit.Column(8, Kit.Text(KindText(item.Kind) + " · " + StateText(item.Status.ToString()), "subtitle"), Kit.Selectable(item.Content, "body"),
            Kit.Text($"{(item.Scope == MemoryScope.Global ? "All projects" : "This project")} · {item.Confidence:P0} confidence · {item.UpdatedAt.ToLocalTime():g}", "caption"),
            Kit.Text($"Last verified: {item.LastVerifiedAt?.ToLocalTime().ToString("g") ?? "never"} · expires: {item.ExpiresAt?.ToLocalTime().ToString("g") ?? "not set"}", "caption"),
            Kit.Text("Selected because: " + reason.Replace("NeedsVerification", "needs verification", StringComparison.Ordinal), "small"),
            Kit.Text("Source: " + item.Source.Label, "small"),
            item.Source.Reference.Length > 0 ? Kit.Selectable("Reference: " + item.Source.Reference, "small") : null,
            new Expander { Header = "Source provenance", Content = Kit.Column(4, ProvenanceLines(item.Source).Select(line => (Control)Kit.Text(line, "caption")).ToArray()) },
            Kit.Text("Current source and tests always outrank this record.", "caption"),
            Kit.Text("Pinning only changes this overview. Excluding leaves this record out of future lookups. Its source history, other records and anything already in a conversation stay as they are.", "caption"),
            Kit.Text("Use Supersede to correct a statement. Restoring an archived record requires review and retains its expiry.", "caption"),
            Kit.Wrap(item.Scope == MemoryScope.Project ? Kit.Button(item.Tags.Contains("pinned") ? "Unpin from project overview" : "Pin in project overview", () => _ = Guard(async () =>
            { await Task.Run(() => Store.SetPinned(itemGrant, item.Id, !item.Tags.Contains("pinned"))); Refresh(); })) : null,
                item.Status == MemoryStatus.Archived ? Kit.Button("Restore for review", () => _ = Guard(async () =>
                { await Task.Run(() => Store.RestoreArchived(itemGrant, item.Id)); Refresh(); }))
                : item.Scope == MemoryScope.Project && item.Status != MemoryStatus.Superseded ? Kit.Button("Exclude from context", () => _ = Guard(async () =>
                { await Task.Run(() => Store.Archive(itemGrant, item.Id)); Refresh(); })) : null),
            Kit.Wrap(Kit.Button("Verify", () => _ = Guard(async () =>
            {
                if (!await ConfirmAsync("Verify this memory?", "For user statements, this is your attestation. File records require an unchanged source hash. Critical claims still need source inspection.", "Verify")) return;
                await Task.Run(() => Store.Verify(itemGrant, item.Id, root)); Refresh();
            })), Kit.Button("Supersede", () => _ = Guard(() => EditAsync(item))),
            Kit.Button("Archive", () => _ = Guard(async () => { await Task.Run(() => Store.Archive(itemGrant, item.Id)); Refresh(); })),
            item.Scope == MemoryScope.Project && item.Source.Type is not ("import" or "snapshot") && !item.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal) ? Kit.Button("Save a reusable copy", () => _ = Guard(async () =>
            {
                if (!await ConfirmAsync("Promote to global memory?", "This exact statement becomes available across projects. Confirm it contains no private project information: " + item.Content, "Promote")) return;
                await Task.Run(() => Store.Record(itemGrant, item with { Scope = MemoryScope.Global, Source = new("user", "explicit-global-promotion", "User-approved reusable knowledge"), SupersededBy = null, Supersedes = null, Status = MemoryStatus.NeedsVerification })); Refresh();
            })) : null,
            Kit.Button("Delete", () => _ = Guard(async () => { if (await ConfirmAsync("Delete memory?", "The record and graph links are removed. Chat history and source code stay intact.", "Delete")) { await Task.Run(() => Store.Delete(itemGrant, item.Id)); Refresh(); } }), "danger")));
        if (item.Source.Type == "import") controls.Children.Add(Kit.Button("Inspect original source", () => InspectSource(item.Source.Reference)));
        if (item.Source.Type == "snapshot" || item.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal)) controls.Children.Add(Kit.Button("See where this summary came from", () => _ = Guard(async () =>
        {
            var envelope = await Task.Run(() => new MemorySnapshotCapture(Store).Get(itemGrant, item.Source.Reference));
            _detail.Content = Kit.Card(Kit.Column(8, Kit.Text("Agent-provided project summary", "subtitle"), Kit.Text("A short summary an agent wrote. It has not been checked, and it is not a full history.", "small"), Kit.Selectable(JsonSerializer.Serialize(envelope, Json.Options), "small")));
        })));
        controls.Children.Add(new Expander { Header = "Record metadata", Content = Kit.Selectable($"ID: {item.Id}\nSupersedes: {item.Supersedes ?? "none"}\nSuperseded by: {item.SupersededBy ?? "none"}", "caption") });
        _detail.Content = Kit.Card(controls);
    }

    private async void InspectSource(string id)
    {
        var revision = ++_detailRequestRevision;
        _loadingSourceDetail = true;
        try { _detail.Content = Kit.Text("Loading source evidence...", "caption"); }
        finally { _loadingSourceDetail = false; }
        await Guard(async () =>
        {
            var grant = Grant;
            var source = await Task.Run(() => new MemoryIngestion(Store).Get(grant, id));
            if (revision != _detailRequestRevision) return;
            if (source is null) { _detail.Content = Kit.Text("Original source is unavailable."); return; }
            var text = JsonSerializer.Serialize(source, Json.Options);
            var transcript = Kit.Column(10, Kit.Text(source.Title, "subtitle"), Kit.Text(source.Provider + " · historical source, not verified knowledge", "caption"));
            var remaining = 16000;
            foreach (var message in source.Messages.Take(50))
            {
                if (remaining <= 0) break;
                var excerpt = message.Text[..Math.Min(message.Text.Length, Math.Min(remaining, 4000))]; remaining -= excerpt.Length;
                transcript.Children.Add(Kit.Column(3, Kit.Text(message.Role, "caption"), Kit.Selectable(excerpt, "small")));
            }
            _detail.Content = Kit.Column(8, transcript,
                new Expander { Header = "Advanced · source metadata", Content = Kit.Selectable(text[..Math.Min(text.Length, 16000)], "small"), HorizontalAlignment = HorizontalAlignment.Stretch },
                Kit.Button("Extract review candidates", () => _ = Guard(async () => { await Task.Run(() => new MemoryIntelligence(Store).Extract(grant, id)); _section.SelectedItem = "Candidates"; Refresh(); })),
                Kit.Button("Delete source and derived memory", () => _ = Guard(async () =>
                {
                    if (!await ConfirmAsync("Delete imported source?", "Imported history and directly derived memory are removed together. Source code stays intact.", "Delete")) return;
                    await Task.Run(() => new MemoryIngestion(Store).Delete(grant, id)); Refresh();
                }), "danger"));
        });
    }

    private Control Graph(MemoryGraph graph)
    {
        var canvas = new Canvas { Width = 1060 };
        var rows = new int[3];
        var positions = new Dictionary<string, Point>();
        foreach (var node in graph.Nodes)
        {
            var column = node.Kind is "project" or "agent" ? 0 : node.Kind is "file" or "conversation" or "user" or "git" or "test" or "document" or "entity" or "commit" or "session" ? 2 : 1;
            positions[node.Id] = new(column * 360, 30 + rows[column]++ * 85);
        }
        canvas.Height = Math.Max(180, rows.Max() * 85 + 60);
        foreach (var edge in graph.Edges)
        {
            if (!positions.TryGetValue(edge.From, out var a) || !positions.TryGetValue(edge.To, out var b)) continue;
            var line = new Line { StartPoint = a + new Point(150, 20), EndPoint = b + new Point(150, 20), StrokeThickness = 1 }.Res(Shape.StrokeProperty, "Text2Brush");
            ToolTip.SetTip(line, edge.Relation); canvas.Children.Add(line);
        }
        foreach (var node in graph.Nodes)
        {
            var button = Kit.Button(node.Kind + ": " + Kit.Excerpt(node.Label, 28), () =>
            {
                if (node.Record is { } record) Inspect(record, "Actual stored graph relationship");
                else _detail.Content = Kit.Card(Kit.Column(8, Kit.Text(node.Kind, "subtitle"), Kit.Selectable(node.Label), Kit.Selectable("Reference: " + node.Reference, "small"),
                    Kit.Selectable(string.Join('\n', graph.Edges.Where(e => e.From == node.Id || e.To == node.Id).Select(e => e.From + " — " + e.Relation + " — " + e.To)), "small")));
            }, tooltip: node.Label);
            button.Width = 310;
            var position = positions[node.Id]; Canvas.SetLeft(button, position.X); Canvas.SetTop(button, position.Y); canvas.Children.Add(button);
        }
        return Kit.Column(8, Kit.Text($"{graph.Nodes.Count} evidence nodes · {graph.Edges.Count} actual relationships. Select a node to inspect its references.", "small"),
            new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, MaxHeight = 650 });
    }

    private async Task EditAsync(MemoryRecord? old)
    {
        var grant = Grant;
        var root = SelectedProject?.Path ?? "";
        var scope = old?.Scope ?? (_section.SelectedItem as string == "Global" ? MemoryScope.Global : MemoryScope.Project);
        if (grant.ProjectId.Length == 0 && scope != MemoryScope.Global) throw new InvalidOperationException("Open a project first.");
        var text = new TextBox { Text = old?.Content ?? "", AcceptsReturn = true, MinHeight = 110, MaxLength = 8000, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var kind = new ComboBox
        {
            ItemsSource = Enum.GetValues<MemoryKind>(), SelectedItem = old?.Kind ?? MemoryKind.Architecture,
            ItemTemplate = new FuncDataTemplate<MemoryKind>((value, _) => Kit.Text(KindText(value), "body")),
        };
        var source = new TextBox { PlaceholderText = "Optional relative source file (empty = your statement)" };
        AutomationProperties.SetName(text, "Memory statement"); AutomationProperties.SetName(kind, "Memory type"); AutomationProperties.SetName(source, "Source file");
        if (await Window.Dialogs.ShowAsync(old is null ? "Record useful knowledge" : "Supersede memory", Kit.Column(10, text, kind, source,
            Kit.Text("Save a concise statement without secrets. New records need verification. Task state remains in the chat.", "small")), ["Save", "Cancel"]) != 0) return;
        var relative = source.Text?.Trim() ?? "";
        var record = new MemoryRecord { Content = text.Text ?? "", Kind = (MemoryKind)kind.SelectedItem!, Scope = scope,
            Source = relative.Length > 0 ? new("file", relative, relative, await Task.Run(() => MemoryHashes.FileHash(root, relative))) : new("user", "statement", "Explicit user statement") };
        await Task.Run(() => old is null ? Store.Record(grant, record) : Store.Supersede(grant, old.Id, record)); Refresh();
    }

    private async Task CaptureAsync()
    {
        if (_job is not null || _importing) throw new InvalidOperationException("Finish or cancel what the memory page is doing first.");
        var project = SelectedProject ?? throw new InvalidOperationException("Select the destination project first.");
        _importing = true;
        try { await new MemoryCaptureFlow(Window, project).RunAsync(); }
        finally { _importing = false; Refresh(); }
    }
    private async Task ImportAsync()
    {
        if (_job is not null || _importing) throw new InvalidOperationException("An import or indexing job is active. Finish or cancel it first.");
        var project = SelectedProject ?? throw new InvalidOperationException("Open a destination project first.");
        _importing = true;
        try { await new MemoryImportWizard(Window, project).ChooseAsync(); }
        finally { _importing = false; Refresh(); }
    }

    private async Task ImportPathAsync(string file)
    {
        if (_job is not null || _importing) throw new InvalidOperationException("An import or indexing job is active. Finish or cancel it first.");
        var project = SelectedProject ?? throw new InvalidOperationException("Open a destination project first.");
        _importing = true;
        try { await new MemoryImportWizard(Window, project).ReviewAsync(file); }
        finally { _importing = false; Refresh(); }
    }
    private async Task ChooseBundleAsync()
    {
        var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose local embedding.json manifest", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } manifest || System.IO.Path.GetFileName(manifest) != "embedding.json") return;
        var directory = System.IO.Path.GetDirectoryName(manifest)!;
        var ready = await Task.Run(() => Store.ConfigureEmbeddingBundle(directory));
        if (!ready) throw new InvalidOperationException(Store.SemanticUnavailableReason);
        Workspace.Core.Settings.MemoryEmbeddingBundle = directory; Workspace.SaveSettings(); Refresh();
    }

    private async Task RunIndexAsync(bool code)
    {
        if (_job is not null) throw new InvalidOperationException("An import is already running. Cancel it first.");
        var project = SelectedProject ?? throw new InvalidOperationException("Select a project.");
        var grant = Grant; var ignored = Workspace.Project?.IgnoredFolders.ToArray() ?? [];
        using var job = new CancellationTokenSource(); _job = job;
        try
        {
            if (code) await Task.Run(() => new MemoryCodeIndex(Store).IndexAsync(grant, project.Path, ignored,
                new Progress<CodeIndexProgress>(p => Avalonia.Threading.Dispatcher.UIThread.Post(() => _status.Text = $"Code: {p.Changed} changed, {p.Unchanged} unchanged · {project.Name}")), job.Token));
            else await Task.Run(() => Store.RebuildSemanticAsync(grant,
                new Progress<SemanticIndexProgress>(p => Avalonia.Threading.Dispatcher.UIThread.Post(() => _status.Text = $"Semantic: {p.Indexed} indexed · {project.Name}")), job.Token));
        }
        catch (OperationCanceledException) { _status.Text = "Job cancelled. Completed source units are preserved; retry safely resumes code/import work."; }
        finally { _job = null; }
        Refresh();
    }

    private async Task ImportSessionsAsync()
    {
        var selected = SelectedProject ?? throw new InvalidOperationException("Select a project.");
        var grant = Grant;
        var sessions = Workspace.Core.Sessions.List(selected.Path).Where(s => !s.Projectless).Take(100).ToList();
        if (!await ConfirmAsync("Index T-Rex chats?", $"Import up to {sessions.Count} chats from this project as unverified source history. Existing IDs are skipped.", "Import")) return;
        await Task.Run(() => { var ingestion = new MemoryIngestion(Store); foreach (var summary in sessions) if (Workspace.Core.Sessions.Load(summary.Id) is { } session)
            if (!session.Projectless && Trex.Core.Sessions.SessionStore.SamePath(session.Project, selected.Path))
                foreach (var conversation in new TrexSessionImporter().Parse(JsonSerializer.Serialize(session, Json.Options))) ingestion.Import(grant, conversation); }); Refresh();
    }

    private async Task ExportAsync()
    {
        var grant = _section.SelectedItem as string == "Global" ? Grant with { ReadProject = false } : Grant with { ReadGlobal = false };
        var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export scoped memory", SuggestedFileName = "trex-memory.json" });
        if (file?.TryGetLocalPath() is not { } path) return;
        await File.WriteAllTextAsync(path, await Task.Run(() => Store.Export(grant))); _status.Text = "Memory exported. Imports and ledger are included only in database backups.";
    }
    private async Task BackupAsync()
    {
        if (!await ConfirmAsync("Back up all memory?", "The database backup contains every project's memory, global memory, imported history and agent ledger in plain local storage. Keep it private.", "Choose file")) return;
        var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Back up memory database", SuggestedFileName = "trex-memory-backup.db" });
        if (file?.TryGetLocalPath() is not { } path) return;
        await Task.Run(() => Store.Backup(path)); _status.Text = "Memory backup created.";
    }
    private async Task RestoreAsync()
    {
        var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose memory backup" });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        if (!await ConfirmAsync("Restore all memory?", "This replaces every project's memory, ledger and imports. A safety backup is created first. Chats, settings and source code are unchanged.", "Restore")) return;
        var safety = await Task.Run(() => Store.Restore(path)); ShowRestoreNotice(safety); LoadProjects();
    }
    private async Task DeleteProjectAsync()
    {
        var grant = Grant;
        if (!await ConfirmAsync($"Delete the memory of {System.IO.Path.GetFileName(grant.ProjectId)}?", "All project memory, imported sources, agent activity and graph links are removed. Global memory, chats and source code are unchanged.", "Delete")) return;
        await Task.Run(() => Store.DeleteProject(grant)); Refresh();
    }
    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { await Window.Dialogs.MessageAsync("Memory action could not finish", "Nothing was changed.\n\n" + Trex.Core.Runtime.Redactor.Redact(ex.Message), "Close"); }
    }
    private Task<bool> ConfirmAsync(string title, string message, string confirm) => Window.ConfirmAsync(title, message, confirm, "Cancel");
}
