using Avalonia.LogicalTree;
using Trex.Core.Connections;
using Trex.Core.Integrations;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

/// <summary>
/// The Tools hub. One searchable list over every kind of capability, with tabs for the questions people ask:
/// what do I have, what can I add, which skills, which MCP servers, what needs attention, and how do I add my own.
/// </summary>
public sealed partial class ConnectionsPage
{
    private IReadOnlyList<CapabilityEntry> _capabilities = [];
    private IReadOnlyList<ToolRow> _rows = [];
    private readonly TextBox _search = new() { PlaceholderText = "Search for something T-Rex can do (a skill, a tool, a program)" };
    private readonly ResponsiveGrid _list = new() { MinCellWidth = 300, Gap = 12 };
    private readonly Dictionary<string, TextBlock> _jobLines = new(StringComparer.OrdinalIgnoreCase);
    private string _jobSignature = "";
    private int _jobRefreshQueued;
    private string? _focusId;
    private string? _pendingFocus;
    private Control? _focusCard;
    private readonly TextBlock _count = Kit.Text("", "caption");
    private readonly TextBlock _banner = Kit.Text("", "small");
    private readonly TextBlock _filesNote = Kit.Text("", "small", "WarningBrush");
    private string? _filesPath;
    private string[] _projectFiles = [];
    private string _filesProblem = "";

    /// <summary>The latest background read of the project folder, for tests.</summary>
    internal Task ProjectFilesLoad { get; private set; } = Task.CompletedTask;

    internal const string ProjectFilesProblemText = "T-Rex could not read the project folder, so suggestions based on its files are left out.";
    private readonly WrapPanel _tabs = Kit.Wrap();
    private readonly WrapPanel _summary = Kit.Wrap();
    // The page's own actions, held apart from the status badges: in the same wrapping row a lone "Permissions" landed under the badges
    // and read as a heading for the tabs below it.
    private readonly WrapPanel _summaryActions = Kit.Wrap();
    // "+ Add" is an action beside the tabs, in its own column: inside the wrapped strip it landed alone on a second line.
    private readonly ContentControl _addSlot = new();
    private readonly ContentControl _filterRow = new();
    private readonly ContentControl _extra = new();
    private readonly Dictionary<string, Control> _panelCache = new(StringComparer.Ordinal);
    private string _tab = "Installed";
    private bool _tabChosen;
    private bool _filtersOpen;
    private string _type = "All types", _source = "All sources", _team = "Any team";
    private string? _expanded;
    private int _limit = 40;
    private bool _capabilityBusy;
    private CancellationTokenSource? _diagnosticCancellation;
    private readonly TextBlock _diagnosticStatus = Kit.Text("", "small");
    private Button? _cancelCheck;
    private Control? _addPanel;
    private const string AddTab = "Add";

    private Control BuildHub()
    {
        AutomationProperties.SetName(_search, "Search tools");
        _search.TextChanged += (_, _) => { _limit = 40; if (_focusId is not null && FindRow(_focusId)?.Name != _search.Text) _focusId = null; RenderRows(); };
        Workspace.Core.Integrations.Jobs.Changed += OnJobsChanged;
        Trex.Core.Integrations.IntegrationProbe.Changed += OnJobsChanged;
        _banner.TextWrapping = TextWrapping.Wrap;
        _cancelCheck = Kit.Button("Cancel check", () => _diagnosticCancellation?.Cancel(), "subtle");
        var summaryRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        summaryRow.Children.Add(_summary);
        _summaryActions.VerticalAlignment = VerticalAlignment.Center;
        _summaryActions.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_summaryActions, 1);
        summaryRow.Children.Add(_summaryActions);
        var tabRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        tabRow.Children.Add(_tabs);
        _addSlot.VerticalAlignment = VerticalAlignment.Top;
        _addSlot.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_addSlot, 1);
        tabRow.Children.Add(_addSlot);
        var page = Kit.Page(Kit.Column(14,
            // Skills live on their own page with one count; the button is the way across, and it carries no number of its own.
            Kit.PageHeader("Tools", "What your agents can use: connected tools, GitHub projects, programs and extensions.", summaryRow), tabRow, _filterRow, _banner, _filesNote,
            Kit.Row(8, _diagnosticStatus, _cancelCheck), _extra, _list, _count), 1240);
        RefreshHub();
        return page;
    }

    private void RefreshHub()
    {
        using var lookup = Trex.Core.Skills.SkillManager.LookUpToolsOnce();
        var team = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        var files = ProjectFiles();
        _filesNote.Text = _filesProblem;
        _filesNote.IsVisible = _filesProblem.Length > 0;
        _capabilities = CapabilityHub.Build(Workspace.Core, Workspace.Connections(), files, team,
            team?.Efficiency == EfficiencyHint.LocalFirst || Workspace.Settings.Routing == Trex.Core.Settings.RoutingPreset.LocalOnly,
            useProfileTeam: false);
        _rows = ToolsCatalog.Build(Workspace.Core, _capabilities, team?.Id);
        _jobSignature = JobSignature();
        // On a fresh install the Installed tab is an empty room. Open on Discover instead, until the user picks a tab.
        if (!_tabChosen) _tab = DefaultTab(_rows.Any(row => row.Installed || row.UnregisteredFolder is not null));
        ApplyPendingFocus();
        RenderList();
    }

    /// <summary>
    /// The project's file names that the last background read found. Reading the folder
    /// is never done on the UI thread: a project on a network share or a synced folder
    /// would freeze the window on every refresh. A new read starts here; when it finds
    /// something different, the hub refreshes once more with it.
    /// </summary>
    private string[] ProjectFiles()
    {
        var path = Workspace.Project?.Path;
        if (path != _filesPath) { _filesPath = path; _projectFiles = []; _filesProblem = ""; }
        if (path is not null && ProjectFilesLoad.IsCompleted) ProjectFilesLoad = LoadProjectFilesAsync(path);
        return _projectFiles;
    }

    private async Task LoadProjectFilesAsync(string path)
    {
        var (files, problem) = await Task.Run(() => ReadProjectFiles(path, Directory.EnumerateFiles));
        if (path != _filesPath || files.SequenceEqual(_projectFiles) && problem == _filesProblem) return;
        _projectFiles = files;
        _filesProblem = problem;
        RefreshHub();
    }

    /// <summary>Up to 128 file names at the top of the project folder; an unreadable folder gives none and a message.</summary>
    internal static (string[] Files, string Problem) ReadProjectFiles(string path, Func<string, IEnumerable<string>> enumerate)
    {
        try
        {
            if (!Directory.Exists(path)) return ([], "");
            return (enumerate(path).Take(128).Select(Path.GetFileName).OfType<string>().ToArray(), "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ([], ProjectFilesProblemText);
        }
    }

    /// <summary>
    /// Opens Tools on one tool: the right tab (Installed or Discover), filters cleared, the search set to its name, its details open, the card highlighted
    /// and scrolled into view. <paramref name="toolId"/> may be a library id, a program id, a skill id or a row id.
    /// </summary>
    internal void OpenTool(string toolId)
    {
        _pendingFocus = toolId;
        RefreshHub();
        Window.Navigate("connections");
    }

    private ToolRow? FindRow(string toolId) => _rows.FirstOrDefault(row => row.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase)
        || row.Id.Equals("library:" + toolId, StringComparison.OrdinalIgnoreCase) || row.Id.Equals("program:" + toolId, StringComparison.OrdinalIgnoreCase)
        || row.Program?.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase) == true || row.Capability?.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase) == true
        || row.Library?.Entry.Id.Equals(toolId, StringComparison.OrdinalIgnoreCase) == true);

    private void ApplyPendingFocus()
    {
        if (_pendingFocus is not { } wanted) return;
        _pendingFocus = null;
        if (FindRow(wanted) is not { } row) return;
        _tab = row.Installed || row.UnregisteredFolder is not null ? "Installed" : "Discover";
        _tabChosen = true;
        _type = "All types"; _source = "All sources"; _team = "Any team"; _limit = 40;
        _search.Text = row.Name;
        _expanded = row.Id; _focusId = row.Id;
    }

    /// <summary>Rebuilds the rows from the capabilities already loaded. Cheap enough to run the moment a click starts an install.</summary>
    private void RebuildRows()
    {
        var team = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        _rows = ToolsCatalog.Build(Workspace.Core, _capabilities, team?.Id);
        _jobSignature = JobSignature();
        RenderList();
    }

    private string JobSignature() => string.Join("|", Workspace.Core.Integrations.Jobs.All().Select(job => job.Id + ":" + job.State));

    /// <summary>Install jobs print often. Only a change of state rebuilds the cards; output lines update their text in place.</summary>
    private void OnJobsChanged()
    {
        if (Interlocked.Exchange(ref _jobRefreshQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _jobRefreshQueued, 0);
            if (JobSignature() != _jobSignature) { RebuildRows(); return; }
            foreach (var (id, text) in _jobLines)
                if (Workspace.Core.Integrations.Jobs.Get(id) is { Active: true } job) text.Text = job.Message;
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ layout

    private void RenderList()
    {
        if (_cancelCheck is not null) _cancelCheck.IsVisible = _diagnosticCancellation is not null;
        _diagnosticStatus.IsVisible = !string.IsNullOrWhiteSpace(_diagnosticStatus.Text);
        BuildSummary();
        BuildTabs();
        foreach (var panel in _panelCache.Values) Detach(panel);
        _list.Children.Clear();
        _extra.Content = null;
        if (_tab == CatalogTab)
        {
            // Browse by the program a person has open. Adding one runs the same install, key, connect and test path as the rest of Tools.
            _filterRow.Content = null;
            _banner.Text = "Free, open-source servers for the programs you use. Adding one installs the pinned package and tests the connection.";
            _extra.Content = BuildCatalogPanel();
            _count.Text = "";
            return;
        }
        if (_tab == AddTab)
        {
            _filterRow.Content = null;
            _banner.Text = "Add your own. Nothing here installs until it has shown you what it will do.";
            _extra.Content = _addPanel ??= BuildAddPanel();
            _count.Text = "";
            return;
        }
        _filterRow.Content = BuildFilters();
        _extra.Content = TabExtras();
        RenderRows();
    }

    /// <summary>The rows and their banner only. Typing in the search box redraws this and leaves the search box itself alone, so focus stays.</summary>
    private void RenderRows()
    {
        if (_tab is AddTab or CatalogTab) return;
        foreach (var panel in _panelCache.Values) Detach(panel);
        _list.Children.Clear();
        _jobLines.Clear();
        _focusCard = null;
        var shown = ToolsCatalog.Filter(_rows, _tab, _search.Text ?? "", _type, _team, _source);
        _banner.Text = _tab switch
        {
            "Installed" => "What you already have: skills, connected tools, projects and programs that are installed or added.",
            "Discover" => "What you can add. Nothing installs by itself; each install shows its source, permissions and requirements first.",
            "Skills" => "Skills are instructions that make agents better at a kind of work. Skills you copy into the skills folder appear here automatically.",
            "Connected tools" => "Connected tools and connectors give agents tools and services. Connection status is only shown as connected after a real check.",
            _ => "These need a decision from you: setup, an account, permissions, a repair or registration.",
        };
        foreach (var row in shown.Take(_limit)) _list.Children.Add(RowView(row));
        if (shown.Count == 0)
        {
            var filtered = (_search.Text ?? "").Trim().Length > 0 || _type != "All types" || _source != "All sources" || _team != "Any team";
            var empty = Kit.Card(Kit.Column(6, Kit.Text(EmptyTitle(_tab, filtered), "subtitle"),
                Kit.Text((_tab, filtered) switch
                {
                    ("Installed", false) => "Open Discover to find something, or Add to import your own.",
                    ("Connected tools", false) => "A connected tool gives agents a service they can use. Add one, or open Discover.",
                    _ => "Change the search or filters. Nothing was installed or started.",
                }, "small"),
                Kit.Wrap(Kit.Button("Open Discover", () => SelectTab("Discover"), "subtle"), Kit.Button("Add your own", () => SelectTab(AddTab), "subtle"))), 14);
            ResponsiveGrid.SetSpan(empty, true);
            _list.Children.Add(empty);
        }
        if (shown.Count > _limit)
        {
            var more = Kit.Button($"Show {Math.Min(40, shown.Count - _limit)} more of {shown.Count - _limit}", () => { _limit += 40; RenderList(); }, "subtle");
            ResponsiveGrid.SetSpan(more, true);
            _list.Children.Add(more);
        }
        // The tab heading already carries the count; the line is only needed when the list is showing part of it.
        _count.Text = shown.Count > _limit ? CountText(shown.Count, _limit) : "";
        if (_focusCard is { } target)
            Dispatcher.UIThread.Post(() => Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Background), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The footer: how many cards are on screen and, when the list stops at the
    /// limit, how many match in all.
    /// </summary>
    internal static Tone StatusTone(ToolRow row) => row.Status switch
    {
        ToolStatus.Ready => Tone.Success,
        ToolStatus.Installing => Tone.Accent,
        ToolStatus.Attention => row.Failed ? Tone.Danger : Tone.Warning,
        ToolStatus.NeedsSetup => Tone.Warning,
        _ => Tone.Neutral,
    };

    internal static string CountText(int matches, int limit) =>
        matches <= limit ? $"{matches} shown" : $"{limit} of {matches} shown";

    private static void Detach(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel: panel.Children.Remove(control); break;
            case ContentControl host: host.Content = null; break;
            case Decorator decorator: decorator.Child = null; break;
        }
    }

    private void SelectTab(string tab) { _tab = tab; _tabChosen = true; _limit = 40; _expanded = null; _focusId = null; RenderList(); }

    /// <summary>How many of the three filters are narrowing the list, so the button can say so.</summary>
    internal static int ActiveFilters(string type, string source, string team) =>
        (type != "All types" ? 1 : 0) + (source != "All sources" ? 1 : 0) + (team != "Any team" ? 1 : 0);

    /// <summary>The filters button's own words.</summary>
    /// <summary>A state is stated whole. A long one moves under the name and wraps; it is never cut to fit beside it.</summary>
    internal static bool StatusNeedsOwnLine(string text) => text.Length > 24;

    internal static Border StatusPill(string text, Tone tone)
    {
        var pill = Kit.Badge(text, tone);
        foreach (var label in pill.GetLogicalDescendants().OfType<TextBlock>()) label.TextWrapping = TextWrapping.Wrap;
        ToolTip.SetTip(pill, text);
        return pill;
    }

    /// <summary>The Filters control is a button, so it has an outline and a chevron that says it opens something.</summary>
    internal static Button FiltersButton(int active, bool open, Action click)
    {
        var button = Kit.Button(FiltersLabel(active), click, "outline");
        button.Content = null;
        button.Content = Kit.Row(6, new TextBlock { Text = FiltersLabel(active), VerticalAlignment = VerticalAlignment.Center }, Kit.Icon(open ? Icons.ChevronUp : Icons.ChevronDown, 14, "Text2Brush"));
        return button;
    }

    internal static string FiltersLabel(int active) => active > 0 ? $"Filters ({active})" : "Filters";

    /// <summary>The tab the hub opens on: Discover until something is installed.</summary>
    internal static string DefaultTab(bool anythingInstalled) => anythingInstalled ? "Installed" : "Discover";

    /// <summary>
    /// What the empty card says. On a fresh install the Installed tab is empty because nothing is installed yet,
    /// not because a search failed, so it must not say "Nothing matches."
    /// </summary>
    internal static string EmptyTitle(string tab, bool filtered) => (tab, filtered) switch
    {
        ("Installed", false) => "Nothing installed yet",
        // A tab that only shows what is connected says so when nothing is, rather than reporting a failed search.
        ("Connected tools", false) => "Nothing connected yet",
        _ => "Nothing matches.",
    };

    private void BuildSummary()
    {
        var (installed, available, attention, enabled) = ToolsCatalog.Counts(_rows);
        _summary.Children.Clear();
        _summary.ItemSpacing = 8; _summary.LineSpacing = 8;
        // The tabs carry the installed and discoverable counts, so the chips say only what no tab says. A fact stated twice on
        // one screen makes a person wonder which number to believe.
        // The tabs carry the installed, discoverable and attention counts. A chip repeating one of them, especially a zero,
        // is the same fact twice; the chips say only what no tab says.
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Children.Add(Kit.Badge($"{enabled} enabled", Tone.Accent));
        _summary.IsVisible = enabled > 0;
        _summaryActions.Children.Clear();
        _summaryActions.ItemSpacing = 8; _summaryActions.LineSpacing = 8;
        var updates = Workspace.Core.Skills.AvailableUpdates().Count;
        if (updates > 0) _summaryActions.Children.Add(Kit.Button($"Update {updates} skill{(updates == 1 ? "" : "s")}", () => _ = UpdateSkillsAsync(), "primary", Icons.Download));
        _summaryActions.Children.Add(Kit.Button("Open Skills", () => Window.Navigate("skills"), "subtle", Icons.Skills));
        // The two that are used least are icons with their name in a tooltip, so the row fits beside the title.
        _summaryActions.Children.Add(Kit.IconButton(Icons.Refresh, "Refresh", () => { if (Workspace.Core.Platform is Trex.Core.Platform.PlatformServiceBase local) local.RefreshSearchPath(); Workspace.NotifyConnectionsChanged(); RefreshHub(); }));
        _summaryActions.Children.Add(Kit.IconButton(Icons.Lock, "Permissions", () => _ = PermissionsView.ShowAsync(Window)));
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        _tabs.ItemSpacing = 6; _tabs.LineSpacing = 6;
        foreach (var tab in ToolsCatalog.Tabs)
        {
            var selected = tab;
            var count = tab is CatalogTab ? "" : $" ({_rows.Count(row => ToolsCatalog.InTab(row, selected))})";
            var button = Kit.Button(tab + count, () => SelectTab(selected), _tab == tab ? "primary" : "subtle", tab == AddTab ? Icons.Plus : null);
            AutomationProperties.SetName(button, "Tools: " + tab);
            _tabs.Children.Add(button);
        }
        var add = Kit.Button("Add", () => SelectTab(AddTab), _tab == AddTab ? "primary" : "subtle", Icons.Plus);
        AutomationProperties.SetName(add, "Tools: " + AddTab);
        ToolTip.SetTip(add, "Import a skill, add a connected tool, or register a program you already have.");
        _addSlot.Content = add;
    }

    private Control BuildFilters()
    {
        var types = new[] { "All types", "Skill", "Connected tool", "Connector", "GitHub project", "Program", "Extension" }.Select(value => (value, value));
        var sources = new[] { "All sources" }.Concat(_rows.Select(row => row.Origin).Distinct().Order()).Select(value => (value, value));
        var teams = new[] { "Any team", "Current team" }.Concat(DepartmentCustomization.All(Workspace.Settings).Select(team => team.Name).Order()).Select(value => (value, value));
        Detach(_search);
        _search.HorizontalAlignment = HorizontalAlignment.Stretch;
        var selectors = Kit.Wrap(
            Kit.Combo(types, _type, value => { _type = value; _limit = 40; RenderList(); }, 125),
            Kit.Combo(sources, _source, value => { _source = value; _limit = 40; RenderList(); }, 165),
            Kit.Combo(teams, _team, value => { _team = value; _limit = 40; RenderList(); }, 150));
        selectors.ItemSpacing = 8; selectors.LineSpacing = 8;
        // Three dropdowns sat above the first card, so searching meant choosing among types, sources and teams first.
        var active = ActiveFilters(_type, _source, _team);
        selectors.IsVisible = _filtersOpen || active > 0;
        var filters = FiltersButton(active, _filtersOpen || active > 0, () => { _filtersOpen = !_filtersOpen; RenderList(); });
        AutomationProperties.SetName(filters, "Tools: Filters");
        var row = active > 0
            ? Kit.Row(8, filters, Kit.Button("Clear filters", () => { _type = "All types"; _source = "All sources"; _team = "Any team"; _limit = 40; _filtersOpen = false; RenderList(); }, "subtle"))
            : Kit.Row(8, filters);
        return Kit.Column(8, _search, row, selectors);
    }

    private Control? TabExtras()
    {
        switch (_tab)
        {
            case "Skills":
                return Kit.Wrap(Kit.Button("Import a skill from GitHub, a folder or a zip", () => SelectTab(AddTab), "subtle", Icons.Plus),
                    Kit.Button("Show the skills folder", () => Workspace.Core.Platform.RevealInFileManager(Workspace.Core.Platform.Paths.Skills), "subtle", Icons.Folder));
            case "Connected tools":
                var external = Workspace.Core.Connections.Scanner.Scan(Workspace.Project?.Path)
                    .Where(server => !Trex.Core.Connections.McpConsent.IsApproved(server, Workspace.Settings.AcknowledgedMcp)).ToList();
                var bar = Kit.Wrap(Kit.Button("Add a connected tool", () => SelectTab(AddTab), "subtle", Icons.Plus),
                    Kit.Button("Scan this computer again", () => _ = Workspace.ScanAsync(), "subtle", Icons.Refresh));
                return external.Count > 0 ? Kit.Column(12, bar, ExternalSection(external)) : bar;
        }
        return null;
    }

    private Control BuildAddPanel()
    {
        var skills = Window.Page<SkillsPage>("skills");
        var custom = Kit.Card(Kit.Column(8, Kit.Text("Other connections", "subtitle"),
            Kit.Text("Search the public MCP Registry, or add any command, website or program T-Rex can talk to.", "small"),
            Kit.Button("Find or add a server…", () => _ = new AddConnectionDialog(Window, Ui).ShowAsync(), "subtle", Icons.Plug)), 14);
        return Kit.Column(14, skills.AddOwnPanel(() => { Workspace.NotifyConnectionsChanged(); RefreshHub(); }), custom);
    }

    // ------------------------------------------------------------------ rows

    /// <summary>One tool as a card. Name and status on top, a short description and facts in the middle, and the actions pinned to the bottom so cards in a row line up.</summary>
    private Control RowView(ToolRow row)
    {
        var open = _expanded == row.Id;
        var installing = row.Status == ToolStatus.Installing;
        var entry = row.Library?.Entry;
        var job = entry is null ? null : Workspace.Core.Integrations.Jobs.Get(entry.Id);

        var name = Kit.Text(row.Name, "subtitle");
        name.TextWrapping = TextWrapping.Wrap; name.MaxLines = 2; name.TextTrimming = TextTrimming.CharacterEllipsis;
        var tone = StatusTone(row);
        var statusText = row.Status == ToolStatus.Disabled ? "Disabled" : installing ? "Installing…"
            // A program that is here and works says so: it used to read "Needs attention" beside a green tick.
            // The long form ("no live app control") is in the details, and the description under the name says it in words.
            : row.Status == ToolStatus.Ready && (row.StatusText == "Needs attention" || row.StatusText.Contains("no live app control")) ? "Ready" : row.StatusText;
        var pill = StatusPill(statusText, tone);
        var status = Kit.Row(6, installing ? new BusySpinner(15) : null, pill);
        status.VerticalAlignment = VerticalAlignment.Top;
        Control header;
        if (StatusNeedsOwnLine(statusText)) header = Kit.Column(6, name, status);
        else
        {
            var beside = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            beside.Children.Add(name);
            Grid.SetColumn(status, 1);
            beside.Children.Add(status);
            header = beside;
        }

        var badges = Kit.Wrap(Kit.Badge(row.TypeLabel, Tone.Neutral), Kit.Badge(row.Origin.Length > 36 ? row.Origin[..36] + "…" : row.Origin, Tone.Info));
        badges.ItemSpacing = 6; badges.LineSpacing = 4;

        var summary = Kit.Text(row.Summary, "small");
        summary.TextWrapping = TextWrapping.Wrap; summary.MaxLines = 2; summary.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(summary, row.Summary);
        var middle = Kit.Column(4, summary);
        if (row.Meta.Length > 0 && row.Meta != "Built-in integration catalog")
        {
            var meta = Kit.Text(row.Meta, "caption", "Text2Brush");
            meta.TextWrapping = TextWrapping.NoWrap; meta.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(meta, row.Meta);
            middle.Children.Add(meta);
        }
        if (!row.Installed && !installing && FitOf(row) is { } fit)
        {
            var size = Kit.Text(fit.Short, "caption", FitBrush(fit));
            size.TextWrapping = TextWrapping.Wrap;
            ToolTip.SetTip(size, fit.Line + (fit.Checked.Length > 0 ? " Size read " + fit.Checked + "." : "") + "\nThis computer: " + (_computer?.Describe() ?? ""));
            AutomationProperties.SetName(size, "Size of " + row.Name);
            middle.Children.Add(size);
        }
        if (installing)
        {
            var live = Kit.Text(job?.Message ?? "Starting…", "caption", "AccentBrush");
            live.TextWrapping = TextWrapping.NoWrap; live.TextTrimming = TextTrimming.CharacterEllipsis;
            if (entry is not null) _jobLines[entry.Id] = live;
            middle.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3 });
            middle.Children.Add(live);
        }
        else if (job is { State: InstallJobState.Failed })
        {
            var problem = Kit.Text(job.Message, "caption", "DangerBrush");
            problem.TextWrapping = TextWrapping.Wrap; problem.MaxLines = 2; problem.TextTrimming = TextTrimming.CharacterEllipsis;
            middle.Children.Add(problem);
        }
        if (row.DuplicateOf.Length > 0)
        {
            var twin = Kit.Text("Also listed as " + row.DuplicateOf + ". Install only one.", "caption", "WarningBrush");
            twin.TextTrimming = TextTrimming.CharacterEllipsis;
            middle.Children.Add(twin);
        }

        Control footer;
        var toggle = Kit.Button(open ? "Hide details" : "Details", () => { _expanded = open ? null : row.Id; RenderList(); }, "link");
        AutomationProperties.SetName(toggle, "Details: " + row.Name);
        if (installing && entry is not null)
        {
            var busy = Kit.Button("Installing…", () => { }, "primary");
            busy.IsEnabled = false;
            AutomationProperties.SetName(busy, "Installing: " + row.Name);
            var cancel = Kit.Button("Cancel", () => CancelInstall(entry), "subtle", Icons.Stop);
            AutomationProperties.SetName(cancel, "Cancel installation: " + row.Name);
            footer = Kit.Wrap(busy, cancel, toggle);
        }
        else
        {
            var (label, action) = Primary(row);
            var primary = Kit.Button(label, () => { _ = action(); }, row.Installed && !row.NeedsAttention ? "subtle" : "primary",
                null, row.Library?.Entry is { Install: IntegrationInstall.Command } command && !row.Installed ? "Runs: " + command.InstallCommandText : null);
            primary.IsEnabled = !_capabilityBusy;
            AutomationProperties.SetName(primary, $"{label}: {row.Name}");
            // A card whose first button already opens its details needs no second "Details" beside it.
            footer = label == "Details" ? Kit.Wrap(open ? toggle : primary) : Kit.Wrap(primary, toggle);
        }
        if (footer is WrapPanel wrap) { wrap.ItemSpacing = 8; wrap.LineSpacing = 6; }

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 8 };
        void Put(Control control, int rowIndex) { Grid.SetRow(control, rowIndex); grid.Children.Add(control); }
        Put(header, 0); Put(badges, 1); Put(middle, 2); Put(footer, 4);
        footer.VerticalAlignment = VerticalAlignment.Bottom;
        var body = Kit.Column(10, grid);
        if (open) body.Children.Add(DetailsFor(row));
        var card = Kit.Card(body, 14);
        card.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(card, (row.Id == _focusId ? "Selected tool card: " : "Tool card: ") + row.Name);
        if (row.Id == _focusId)
        {
            card.BorderThickness = new Thickness(2);
            card.Res(Border.BorderBrushProperty, "AccentBrush");
            _focusCard = card;
        }
        if (open) ResponsiveGrid.SetSpan(card, true);
        return card;
    }

    private void CancelInstall(IntegrationEntry entry)
    {
        Workspace.Core.Integrations.CancelInstall(entry.Id);
        RebuildRows();
    }

    /// <summary>Starts an install at the moment of the click: the job exists before this returns, so the card shows Installing, a spinner and Cancel at once.</summary>
    private Trex.Core.Platform.ComputerProfile? _computer;
    /// <summary>The computer as the cards judge by it; read again for each install, when the free space matters.</summary>
    private Trex.Core.Platform.ComputerProfile Computer => _computer ??= Workspace.Core.Computer;

    private ToolFit? FitOf(ToolRow row) => row switch
    {
        { Library.Entry: { } library } => ToolFits.For(library, Computer),
        { Program: { } program } => ToolFits.For(program, Computer),
        { Capability.Manifest: { } manifest } => ToolFits.For(manifest, Computer),
        { ExtensionId: { } extension } => ToolFits.ForExtension(extension, Computer),
        _ => null,
    };

    internal static string FitBrush(ToolFit fit) => fit.Level switch { FitLevel.Good => "Text2Brush", FitLevel.Slow => "WarningBrush", _ => "DangerBrush" };

    /// <summary>
    /// Installs at once when the tool suits this computer: its size stands on the card. A tool that is too heavy, has no room or would be slow
    /// is said to be so first, with the lighter one a press away.
    /// </summary>
    internal void StartInstall(IntegrationEntry entry)
    {
        _computer = null;
        var fit = ToolFits.For(entry, Computer);
        if (fit.Level == FitLevel.Good) { InstallNow(entry); return; }
        _ = AskThenInstallAsync(entry, fit);
    }

    private async Task AskThenInstallAsync(IntegrationEntry entry, ToolFit fit)
    {
        var lighter = IntegrationCatalog.Get(ToolFits.LighterThan(entry.Id));
        if (lighter is not null && (lighter.Install != IntegrationInstall.Command || Workspace.Core.Integrations.View(lighter).Status == IntegrationStatus.Installed)) lighter = null;
        var body = Kit.Column(8, Kit.Text(fit.SizeText, "body"), Kit.Text(fit.Reason, "body", FitBrush(fit)), fit.Lighter.Length > 0 ? Kit.Text(fit.Lighter, "body") : null,
            Kit.Text("This computer: " + Computer.Describe(), "caption"));
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;
        // Without room the install would fail half way and leave its pieces behind, so it is not offered.
        string[] buttons = [.. lighter is not null ? new[] { "Install " + lighter.Name } : [], .. fit.Level == FitLevel.NoSpace ? [] : new[] { "Install anyway" }, "Cancel"];
        var choice = await Window.Dialogs.ShowAsync(entry.Name + ": " + fit.LevelText.ToLowerInvariant(), body, buttons, defaultIndex: 0, cancelIndex: buttons.Length - 1);
        if (choice < 0 || choice >= buttons.Length || buttons[choice] == "Cancel") return;
        InstallNow(buttons[choice] == "Install anyway" ? entry : lighter!);
    }

    private void InstallNow(IntegrationEntry entry)
    {
        var run = Workspace.Core.Integrations.InstallAsync(entry, null, CancellationToken.None);
        if (_rows.Count > 0) RebuildRows();
        _ = ObserveInstallAsync(run);
    }

    private async Task ObserveInstallAsync(Task<IntegrationResult> run)
    {
        try { await run.ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Window.Toast("Installation failed", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
        finally { Workspace.NotifyConnectionsChanged(); if (_rows.Count > 0) RebuildRows(); }
    }

    private (string Label, Func<Task> Action) Primary(ToolRow row)
    {
        Task Expand() { _expanded = row.Id; RenderList(); return Task.CompletedTask; }
        if (row.UnregisteredFolder is { } folder && row.Status != ToolStatus.Attention) return ("Register", () => RegisterSkillAsync(folder));
        if (row.UnregisteredFolder is not null) return ("Details", Expand);
        switch (row.Type)
        {
            case ToolType.Skill or ToolType.McpServer or ToolType.Connector or ToolType.Program when row.Capability is { } entry:
                return (entry.NextAction switch
                {
                    // A tool's Install opens the wizard that reviews it; only a skill installs straight from the card, so only a skill may say "Install".
                    CapabilityNextAction.Install => entry.Kind == CapabilityKind.Tool ? "Review" : "Install",
                    CapabilityNextAction.Enable => "Enable", CapabilityNextAction.Permissions => "Review permissions",
                    CapabilityNextAction.Profile => "Review limits", CapabilityNextAction.Repair => "Repair", CapabilityNextAction.Account => "Connect account",
                    CapabilityNextAction.Check => "Check connection", CapabilityNextAction.Attach => "Make available to team",
                    CapabilityNextAction.Use => "Use in next task", CapabilityNextAction.Providers => "Agent support", _ => entry.ActionLabel,
                }, async () => await RunBusyAsync(() => ApplyCapabilityActionAsync(entry)));
            case ToolType.GitHubProject when row.Library is { } view:
                if (view.Status == IntegrationStatus.Installed) return ("Manage", Expand);
                if (view.Entry.Install == IntegrationInstall.Command)
                    return (view.Status == IntegrationStatus.Failed ? "Retry install" : "Install", () => { StartInstall(view.Entry); return Task.CompletedTask; });
                return ("Install guide", Expand);
            default:
                // This button only opens the details, and the install lives there. Calling it "Install" lost people two clicks.
                return (row.Installed ? "Manage" : "Details", Expand);
        }
    }

    private async Task RunBusyAsync(Func<Task> work)
    {
        if (_capabilityBusy) return;
        _capabilityBusy = true;
        try { await work(); }
        catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        { await Window.Dialogs.MessageAsync("This needs attention", "Part of the setup did not finish. Completed installations remain available.\n\n" + Trex.Core.Runtime.Redactor.Redact(ex.Message)); }
        finally { _capabilityBusy = false; Refresh(); }
    }

    // ------------------------------------------------------------------ details

    private Control DetailsFor(ToolRow row)
    {
        var fields = Kit.Column(5);
        void Fact(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var text = Kit.Selectable(label + ": " + Trex.Core.Runtime.Redactor.ForReading(value), "caption");
            text.TextWrapping = TextWrapping.Wrap;
            fields.Children.Add(text);
        }
        Fact("Type", row.TypeLabel);
        Fact("Status", row.StatusText);
        Fact("Source", row.SourceUrl);
        Fact("Provenance", row.Provenance);
        var details = Kit.Column(10, fields, Kit.Divider());
        switch (row)
        {
            case { UnregisteredFolder: { } folder }:
                Fact("Folder", folder);
                details.Children.Add(Kit.Text("T-Rex found this folder but has not loaded it, so no agent can use it yet. Registering copies it into T-Rex, runs the security scan and shows you the result before anything is enabled.", "small"));
                if (row.Status != ToolStatus.Attention) details.Children.Add(Kit.Button("Register this skill…", () => _ = RegisterSkillAsync(folder), "primary", Icons.Plus));
                break;
            case { Capability: { } entry }:
                details.Children.Add(CapabilityDetails(row, entry));
                if (row.Program is { } installable)
                {
                    details.Children.Add(ProductionDetectButton(RefreshHub));
                    details.Children.Add(ProductionToolCard(installable, RefreshHub));
                }
                break;
            case { Library: { } view }:
                details.Children.Add(LibraryDetails(view, DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project)?.Id, RefreshHub));
                break;
            case { Program: { } tool }:
                details.Children.Add(ProductionDetectButton(RefreshHub));
                details.Children.Add(ProductionToolCard(tool, RefreshHub));
                break;
            case { ExtensionId: ToolsCatalog.GraphifyId }:
                details.Children.Add(Cached("graphify", BuildGraphifyPanel));
                break;
            case { ExtensionId: ToolsCatalog.ScannerId }:
                details.Children.Add(BuildSkillScannerPanel());
                break;
        }
        return details;
    }

    private Control Cached(string key, Func<Control> build)
    {
        if (!_panelCache.TryGetValue(key, out var control)) _panelCache[key] = control = build();
        return control;
    }

    private Control CapabilityDetails(ToolRow row, CapabilityEntry entry)
    {
        var skills = Window.Page<SkillsPage>("skills");
        var column = Kit.Column(8);
        void Line(string text, string classes = "small", string? brush = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var block = Kit.Selectable(text, classes, brush);
            block.TextWrapping = TextWrapping.Wrap;
            column.Children.Add(block);
        }
        Line(entry.Account);
        Line(entry.Access);
        Line("Requirements: " + entry.Requirements);
        if (entry.NeedsConfiguration) Line("Needs configuration. The external runtime has not been verified.", "caption", "WarningBrush");
        Line(entry.Manifest is { } manifest ? "Trust: " + SkillText.Trust(manifest.Trust) + ". " + SkillText.TrustExplanation(manifest.Trust) : "Built in. Nothing is installed for this one.", "caption");
        if (entry.Providers.Count > 0)
            column.Children.Add(new Expander { Header = "Which agents can use it", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = Kit.Column(3, entry.Providers.Select(line => (Control)Kit.Text(line, "caption")).ToArray()) });

        var actions = Kit.Wrap();
        actions.ItemSpacing = 8; actions.LineSpacing = 8;
        if (entry.Installed && entry.Manifest is not null)
        {
            actions.Children.Add(Kit.Button(entry.Enabled ? "Disable" : "Enable", () =>
            {
                try { Workspace.Core.Skills.SetEnabled(entry.Id, !entry.Enabled); Workspace.NotifyConnectionsChanged(); RefreshHub(); }
                catch (SkillException ex) { Window.Toast(entry.Name, ex.Message, ToastKind.Error); }
            }, "subtle"));
            actions.Children.Add(Kit.Button("Permissions", () => _ = RunBusyAsync(() => skills.PermissionsByIdAsync(entry.Id)), "subtle", Icons.Lock));
            actions.Children.Add(Kit.Button("Remove…", () => _ = RunBusyAsync(() => skills.RemoveByIdAsync(entry.Id)), "subtle"));
        }
        if (entry.Installed && entry.Manifest?.Kind == SkillKind.Mcp)
        {
            actions.Children.Add(Kit.Button("Test this connection · no AI", () => _ = RunBusyAsync(() => skills.CheckServerByIdAsync(entry.Id)), "subtle", Icons.Plug));
            var diagnostic = Kit.Button("Run a local test · no AI", () => _ = RunLocalDiagnosticAsync(entry.Id), "subtle");
            diagnostic.IsEnabled = _diagnosticCancellation is null;
            actions.Children.Add(diagnostic);
        }
        actions.Children.Add(Kit.Button("Full review…", () => _ = ReviewCapabilityAsync(entry.Id, detailsOnly: true), "subtle"));
        if (row.SourceUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            actions.Children.Add(Kit.Button("Open source", () => Workspace.Core.Platform.OpenUrl(new Uri(row.SourceUrl)), "link", Icons.External));
        column.Children.Add(actions);
        if (entry.Installed && entry.Manifest?.Kind == SkillKind.Mcp)
        {
            Line(entry.Readiness, "caption");
            if (entry.Diagnostic is { } evidence)
            {
                var parts = new[] { $"Last diagnostic {Kit.Ago(evidence.At)}, {evidence.DurationMs:0} ms",
                    ConnectionCheckNames.Scope(evidence.Scope), evidence.NextAction }
                    .Select(part => part.Trim().TrimEnd('.')).Where(part => part.Length > 0);
                Line(string.Join(". ", parts) + ".", "caption");
            }
        }
        if (entry.Installed && entry.Manifest is not null) column.Children.Add(TeamAvailability(entry));
        return column;
    }

    /// <summary>Which teams get this capability, with an explicit way to add or remove it. Nothing is attached by recommendation alone.</summary>
    private Control TeamAvailability(CapabilityEntry entry)
    {
        var teams = DepartmentCustomization.All(Workspace.Settings);
        var attached = teams.Where(team => Workspace.Settings.TeamSkills.GetValueOrDefault(team.Id)?.Contains(entry.Id) == true).ToList();
        var column = Kit.Column(6, Kit.Text("Available to teams", "caption"));
        column.Children.Add(Kit.Text(attached.Count == 0 ? "No team uses it yet. Teams that list it as recommended: " + (entry.Teams.Count > 0 ? string.Join(", ", entry.Teams) : "none") + "."
            : string.Join(", ", attached.Select(team => team.Name)), "small"));
        var wrap = Kit.Wrap();
        wrap.ItemSpacing = 8; wrap.LineSpacing = 8;
        var selected = teams.FirstOrDefault(team => attached.All(item => item.Id != team.Id))?.Id ?? teams.First().Id;
        if (attached.Count < teams.Count)
        {
            wrap.Children.Add(Kit.Combo(teams.Where(team => attached.All(item => item.Id != team.Id)).Select(team => (team.Id, team.Name)), selected, value => selected = value, 220));
            wrap.Children.Add(Kit.Button("Make available", () => _ = RunBusyAsync(async () =>
            {
                await new SkillSetupService(Workspace.Core.Skills, Workspace.Settings, Workspace.SaveSettings, Window.Page<SkillsPage>("skills").ReviewSkillSecurityAsync)
                    .ApplyAsync(entry.Id, selected, false, true, null, CancellationToken.None);
                Workspace.NotifyConnectionsChanged();
            }), "subtle"));
        }
        foreach (var team in attached)
        {
            var id = team.Id;
            wrap.Children.Add(Kit.Button("Remove from " + team.Name, () =>
            {
                Workspace.Settings.TeamSkills[id] = Workspace.Settings.TeamSkills[id].Where(skill => skill != entry.Id).ToList();
                Workspace.SaveSettings();
                Workspace.NotifyConnectionsChanged();
                RefreshHub();
            }, "subtle"));
        }
        column.Children.Add(wrap);
        return column;
    }

    // ------------------------------------------------------------------ skills

    private async Task RegisterSkillAsync(string folder)
    {
        await RunBusyAsync(async () =>
        {
            try
            {
                var skill = await Workspace.Core.Skills.AddFromFolderAsync(folder, CancellationToken.None, Window.Page<SkillsPage>("skills").ReviewSkillSecurityAsync);
                Window.Toast("Skill registered", skill.Manifest.Name + " is installed. It is off until you make it available to a team.", ToastKind.Success);
                Workspace.NotifyConnectionsChanged();
            }
            catch (SkillException ex) { await Window.Dialogs.MessageAsync("The skill was not registered", "Nothing was registered.\n\n" + ex.Message); }
        });
    }

    private async Task UpdateSkillsAsync()
    {
        // Nothing is downloaded until the user has seen exactly which skills change and chosen them.
        var chosen = await Window.Page<SkillsPage>("skills").ReviewUpdatesAsync();
        if (chosen is null || chosen.Count == 0) return;
        await RunBusyAsync(async () =>
        {
            var count = await Workspace.Core.Skills.UpdateAsync(chosen, null, CancellationToken.None, Window.Page<SkillsPage>("skills").ReviewSkillSecurityAsync);
            Window.Toast("Skills updated", $"{count} skill{(count == 1 ? "" : "s")} updated. Your enabled state and permissions were kept.", ToastKind.Success);
            Workspace.NotifyConnectionsChanged();
        });
    }

    /// <summary>Other pages send people here to review a particular program; show it expanded.</summary>
    public void ShowProductionTool(string id)
    {
        Window.Navigate(Id);
        RefreshHub();
        var target = _rows.FirstOrDefault(row => row.Program?.Id == id);
        _expanded = target?.Id ?? "program:" + id;
        _search.Text = "";
        _type = "All types"; _source = "All sources"; _team = "Any team";
        _tab = target?.Installed == true ? "Installed" : "Discover";
        RenderList();
        Dispatcher.UIThread.Post(() => { if (_productionCards.TryGetValue(id, out var card)) card.BringIntoView(); }, DispatcherPriority.Background);
    }

    private async Task RunLocalDiagnosticAsync(string id)
    {
        if (_diagnosticCancellation is not null) return;
        var item = _capabilities.FirstOrDefault(row => row.Id == id);
        if (item is null) return;
        if (item.NextAction is CapabilityNextAction.Profile or CapabilityNextAction.Permissions or CapabilityNextAction.Enable or CapabilityNextAction.Repair)
        { await Window.Dialogs.MessageAsync("Review setup first", item.Access + " " + item.Status); return; }
        var read = new CheckBox { Content = "Allow one harmless read of a listed resource, or of a check we have reviewed", IsChecked = false };
        var body = Kit.Column(10, Kit.Text("Starts the server, checks that it answers correctly, then stops it. No AI is called and nothing is paid for. Checking an account with the service is a separate step.", "body"),
            read, Kit.Text("A read may look at the document this server exposes, or at browser tab details. The name of a tool is not permission to run anything else. No check output is sent to an agent.", "small"));
        if (await Window.Dialogs.ShowAsync("Local connection diagnostic", body, ["Run check", "Cancel"]) != 0) return;
        using var cancellation = new CancellationTokenSource();
        _diagnosticCancellation = cancellation;
        _diagnosticStatus.Text = "Checking local runtime, initialization and schemas… Use Cancel check to stop.";
        RenderList();
        try
        {
            var core = Workspace.Core;
            bool ProfileAllows() => Workspace.Settings.Permissions.McpTools
                && Workspace.Settings.Permissions.RunCommands && Workspace.Settings.Approvals.AllowCommands
                && (item.Manifest?.Permissions.Contains(SkillPermission.Network) != true
                    || Workspace.Settings.Permissions.Network && Workspace.Settings.Routing != Trex.Core.Settings.RoutingPreset.LocalOnly);
            var result = await new McpDiagnostics(core.Platform, core.Skills, core.McpProbe, core.ConnectionChecks, ProfileAllows)
                .RunAsync(id, read.IsChecked == true, cancellation.Token);
            _diagnosticStatus.Text = result.Message + " " + result.NextAction;
            Workspace.NotifyConnectionsChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { _diagnosticStatus.Text = "Diagnostic unavailable: " + Trex.Core.Runtime.Redactor.Redact(ex.Message) + " Review setup and retry."; }
        finally { _diagnosticCancellation = null; Refresh(); }
    }

    public async Task ReviewCapabilityAsync(string id, bool detailsOnly = false)
    {
        if (_capabilityBusy) return;
        _capabilityBusy = true;
        try
        {
            var item = _capabilities.FirstOrDefault(row => row.Id == id);
            if (item is null) return;
            var manifest = item.Manifest;
            var body = Kit.Column(10, Kit.Text(item.Purpose, "body"), Kit.Text(item.TypeLabel + " · " + item.Status, "small"),
                Kit.Text(item.Account, "small"), Kit.Text(item.Access, "small"), Kit.Text("Requirements: " + item.Requirements, "small"),
                Kit.Text("Source: " + item.Source, "caption"),
                Kit.Text(manifest is null ? "Existing native integration; no extra installation is implied."
                    : "Trust: " + SkillText.Trust(manifest.Trust) + ". " + SkillText.TrustExplanation(manifest.Trust), "caption"),
                Kit.Text(item.Teams.Count > 0 ? "Recommended teams: " + string.Join(", ", item.Teams) : "No specific team recommendation; choose by task requirements.", "caption"),
                Kit.Text("Team attachment: " + (item.Attached ? "attached to current team" : "not attached to current team") + ". Supplied instructions do not prove use; a server check does not prove every tool works.", "caption"));
            foreach (var provider in item.Providers) body.Children.Add(Kit.Text(provider, "small"));
            if (manifest is not null)
            {
                body.Children.Add(new Expander { Header = "Permissions, version and service limits", HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = Kit.Column(6, Kit.Text("Requested: " + string.Join(", ", manifest.Permissions.Select(SkillText.Permission)), "small"),
                        Kit.Text("Version: " + manifest.Version + ". " + manifest.CompatibilityNote, "small"),
                        Kit.Text(SkillCosts.Explanation(SkillCosts.Of(manifest)), "small"),
                        Kit.Text(manifest.Auth?.Note ?? "This connection does not say how to set up an account.", "small")) });
                if (manifest.RequiresAccount) body.Children.Add(Kit.Text("T-Rex cannot see which permissions the service gave you, or when your sign-in runs out. Saving a setting here does not mean you are signed in.", "small"));
            }
            var choice = await Window.Dialogs.ShowAsync(item.Name, new ScrollViewer { Content = body, MaxHeight = 490 },
                [detailsOnly ? "Continue setup" : item.ActionLabel, "Advanced management", "Back"]);
            if (choice == 1)
            {
                if (manifest is not null) await Window.Page<SkillsPage>("skills").ShowByIdAsync(item.Id);
                else if (item.Connection is not null) await Window.Dialogs.ShowAsync(item.Name, Ui.Card(item.Connection), ["Back"]);
            }
            else if (choice == 0)
            {
                RefreshHub();
                var current = _capabilities.FirstOrDefault(row => row.Id == id);
                if (current is null || current.NextAction != item.NextAction || current.Access != item.Access || current.ReviewIdentity != item.ReviewIdentity)
                    await Window.Dialogs.MessageAsync("Tool status changed", "Permissions, connection state or setup changed while this review was open. Review the current next action before continuing.");
                else await ApplyCapabilityActionAsync(current);
            }
        }
        catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        { await Window.Dialogs.MessageAsync("Tool needs attention", "Part of this did not finish. Review setup or retry from here; completed installations remain available.\n\n" + Trex.Core.Runtime.Redactor.Redact(ex.Message)); }
        finally { _capabilityBusy = false; Refresh(); }
    }

    private async Task ApplyCapabilityActionAsync(CapabilityEntry item)
    {
        var skills = Window.Page<SkillsPage>("skills");
        switch (item.NextAction)
        {
            case CapabilityNextAction.Install:
                if (item.Kind == CapabilityKind.Tool) await new ConnectWizard(Window).RunAsync(item.Id);
                else await skills.InstallByIdAsync(item.Id);
                break;
            case CapabilityNextAction.Enable: Workspace.Core.Skills.SetEnabled(item.Id, true); break;
            case CapabilityNextAction.Permissions: await skills.PermissionsByIdAsync(item.Id); break;
            case CapabilityNextAction.Profile:
                var commandPolicy = new CheckBox { Content = "Allow commands under the approval policy", IsChecked = Workspace.Settings.Approvals.AllowCommands };
                commandPolicy.IsCheckedChanged += (_, _) => { Workspace.Settings.Approvals.AllowCommands = commandPolicy.IsChecked == true; Workspace.SaveSettings(); };
                var policy = Kit.Column(10, Kit.Text(item.Access, "body"),
                    Kit.Text("These limits come from your profile and the current privacy policy, not from this tool's permission choices. Safe mode needs a normal restart. Local and private routing still win.", "small"),
                    PermissionsView.Build(Workspace), commandPolicy);
                if (await Window.Dialogs.ShowAsync("Profile limits", new ScrollViewer { Content = policy, MaxHeight = 450 }, ["Back to the tool", "Routing settings"]) == 1) Window.Navigate("agents");
                break;
            case CapabilityNextAction.Account: await skills.ConnectByIdAsync(item.Id); break;
            case CapabilityNextAction.Check: await skills.CheckServerByIdAsync(item.Id); break;
            case CapabilityNextAction.Attach:
                var team = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project)?.Id ?? Workspace.Settings.ActiveJobTeam;
                if (string.IsNullOrWhiteSpace(team))
                {
                    var teams = DepartmentCustomization.All(Workspace.Settings);
                    var selected = teams.First().Id;
                    var picker = Kit.Combo(teams.Select(value => (value.Id, value.Name)), selected, value => selected = value);
                    if (await Window.Dialogs.ShowAsync("Attach to a team", Kit.Column(10, Kit.Text("Choose the team for your next task and make this tool available to it. This does not give new permissions or start a task.", "small"), picker), ["Attach", "Cancel"]) != 0) break;
                    team = selected;
                    Workspace.Settings.ActiveJobTeam = team;
                    Workspace.SaveSettings();
                }
                await new SkillSetupService(Workspace.Core.Skills, Workspace.Settings, Workspace.SaveSettings, skills.ReviewSkillSecurityAsync)
                    .ApplyAsync(item.Id, team, false, true, null, CancellationToken.None);
                break;
            case CapabilityNextAction.Use:
                Workspace.SetSkillOverride(item.Id, true); Window.Navigate("home"); break;
            case CapabilityNextAction.Providers:
                await Window.Dialogs.MessageAsync("Agent support", string.Join("\n", item.Providers) + "\nEnable a compatible agent in AI Team. Native provider configuration is retained."); break;
            case CapabilityNextAction.Repair:
                await skills.SetupSkillForTeamAsync(item.Id, Workspace.Settings.ActiveJobTeam); break;
            case CapabilityNextAction.Existing:
                if (item.Connection?.Actions.FirstOrDefault() is { } action) await Ui.RunAsync(item.Connection, action); break;
        }
        Workspace.NotifyConnectionsChanged();
    }
}
