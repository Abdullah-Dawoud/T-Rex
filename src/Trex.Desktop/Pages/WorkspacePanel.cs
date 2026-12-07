using Trex.Core.Attachments;
using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>A surface with something in it, for the collapsed rail and the panel's strip ("Changes 3").</summary>
public sealed record WorkspaceIndicator(WorkspaceSurface Surface, string Label, string Icon, int Count);

/// <summary>
/// The optional workspace beside the chat. It shows what the current work has
/// produced (changes, browser pages, commands, previews), with direct access to
/// everyday utilities and progressive disclosure for specialist tools. It
/// observes the agents and never sits on their critical path; it never shows an
/// agent's hidden reasoning.
/// </summary>
public sealed partial class WorkspacePanel : UserControl
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".log", ".html", ".htm", ".css", ".js", ".ts", ".tsx", ".jsx",
        ".cs", ".py", ".java", ".kt", ".go", ".rs", ".c", ".h", ".cpp", ".hpp", ".rb", ".php", ".sh", ".ps1", ".sql", ".swift", ".vue", ".svelte", ".csproj", ".slnx", ".props",
    };

    private readonly Workspace _workspace;
    private readonly MainWindow _window;
    private readonly ContentControl _host = new();
    private readonly Button _surfacePicker;
    private readonly Dictionary<WorkspaceSurface, Button> _quickButtons = new();
    private readonly UniformGrid _quickSwitches = new() { Columns = 2, Margin = new Thickness(6, 0, 6, 2) };
    private readonly Dictionary<WorkspaceSurface, Control> _surfaces = new();
    private WorkspaceSurface _selected = WorkspaceSurface.Activity;
    private readonly TabControl _browserTabs = new();
    private readonly TabControl _terminalTabs = new();
    private readonly List<TabItem> _browserItems = [];
    private readonly List<TabItem> _terminalItems = [];
    private int _terminalSerial;
    private readonly Dictionary<string, ObservedTerminalTab> _agentTerminals = new();
    private readonly HashSet<string> _observedUrls = new(StringComparer.OrdinalIgnoreCase);
    // Agent pages are opened in the panel only when the user looks at Browser: observing never loads pages on its own.
    private readonly List<Uri> _pendingUrls = [];
    private readonly StackPanel _browserOffers = new() { Spacing = 2 };
    private readonly Dictionary<string, bool?> _localPreviewStatus = new(StringComparer.OrdinalIgnoreCase);
    private int _browserScope;
    private readonly StackPanel _files = new() { Spacing = 8, Margin = new Thickness(16) };
    private readonly ContentControl _preview = new();
    private readonly ContentControl _diff = new();
    private readonly StackPanel _computerControls = new() { Spacing = 10 };
    private readonly StackPanel _computerLog = new() { Spacing = 10 };
    private readonly ComboBox _liveMode = new() { ItemsSource = new[] { "Off", "Normal", "Detailed" }, MinWidth = 110 };
    private string? _selectedFile;
    private bool _previewUsed;
    // One web preview for the panel; it is moved between pages only through this fixed container.
    private WebPreview? _web;
    private readonly ContentControl _webHeader = new();
    private DockPanel? _webPage;
    private bool _pending;
    private readonly Button _expandButton;
    private WorkspaceSurface? _headerSurface;
    private bool _headerLive;
    private string _lastIndicators = "";

    public event Action? CollapseRequested;
    public event Action? PopOutRequested;
    public event Action? ExpandRequested;
    /// <summary>Raised when a surface appears, disappears or changes its count (the collapsed rail follows it).</summary>
    public event Action? IndicatorsChanged;

    public WorkspacePanel(MainWindow window, ActivityPanel activity)
    {
        _window = window;
        _workspace = window.Workspace;
        _artifactPreviewCache = new(Path.Combine(_workspace.Core.Platform.Paths.CacheRoot, "artifact-versions-v1"));
        _liveMode.SelectedIndex = (int)_workspace.Settings.LiveView;
        Avalonia.Automation.AutomationProperties.SetName(_liveMode, "Live detail");
        _liveMode.SelectionChanged += (_, _) =>
        {
            if (_liveMode.SelectedIndex < 0) return;
            _workspace.Settings.LiveView = (Trex.Core.Settings.LiveViewMode)_liveMode.SelectedIndex;
            _workspace.SaveSettings();
            RefreshSoon();
        };
        // Activity: who is working, run controls, and the recent steps. Everything technical lives here, not in the chat.
        _surfaces[WorkspaceSurface.Activity] = new ScrollViewer
        {
            Content = Kit.Column(14, activity, new Border { Padding = new Thickness(16, 0, 16, 16), Child = Kit.Column(12, _computerControls, _computerLog) }),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _surfaces[WorkspaceSurface.Changes] = _diff;
        _surfaces[WorkspaceSurface.Files] = BuildFilesTab();
        _surfaces[WorkspaceSurface.Preview] = _preview;
        var browserPage = new DockPanel();
        var browserToolbar = Kit.Row(6, Kit.Button("New tab", () => OpenWeb(new Uri("about:blank")), "subtle", Icons.Plus));
        browserToolbar.Margin = new Thickness(8, 4, 8, 2);
        DockPanel.SetDock(browserToolbar, Dock.Top);
        browserPage.Children.Add(browserToolbar);
        var browserOffersScroll = new ScrollViewer { Content = _browserOffers, MaxHeight = 112,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(browserOffersScroll, Dock.Top);
        browserPage.Children.Add(browserOffersScroll); browserPage.Children.Add(_browserTabs);
        _surfaces[WorkspaceSurface.Browser] = browserPage;
        RefreshBrowserOffers();
        _surfaces[WorkspaceSurface.Connections] = new ScrollViewer { Content = _connections };
        var runtimeView = new RuntimeActivityView(window, showNavigation: false, openArtifact: Open);
        _surfaces[WorkspaceSurface.Activity] = runtimeView;
        foreach (var surface in new[] { WorkspaceSurface.Agents, WorkspaceSurface.Tools, WorkspaceSurface.Memory, WorkspaceSurface.Usage, WorkspaceSurface.Problems, WorkspaceSurface.Graph })
            _surfaces[surface] = runtimeView;
        var terminalPage = new DockPanel();
        var monitor = new TabItem
        {
            Header = "Production monitor",
            Content = new RuntimeActivityView(window, openArtifact: Open, productionMonitor: true),
        };
        _terminalItems.Add(monitor);
        Reset(_terminalTabs, _terminalItems, monitor);
        var terminalActions = Kit.Wrap(Kit.Button("New terminal", OpenTerminal, "subtle", Icons.Terminal));
        DockPanel.SetDock(terminalActions, Dock.Top); terminalPage.Children.Add(terminalActions); terminalPage.Children.Add(_terminalTabs);
        _surfaces[WorkspaceSurface.Terminal] = terminalPage;
        _terminalTabs.SelectionChanged += (_, _) => FocusTerminal();

        _surfacePicker = Kit.Button("Activity", () => { }, "subtle");
        _surfacePicker.HorizontalAlignment = HorizontalAlignment.Stretch;
        Avalonia.Automation.AutomationProperties.SetName(_surfacePicker, "More workspace utilities");
        _surfacePicker.Click += (_, _) => ShowMore(_surfacePicker);
        _expandButton = Kit.IconButton(Icons.Expand, "Wider panel", () => ExpandRequested?.Invoke());
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(4, 1, 2, 1) };
        header.Children.Add(_surfacePicker);
        _idePill = Kit.Button("IDE", () => { }, "subtle", Icons.Keyboard);
        _idePill.Padding = new Thickness(8, 2); _idePill.MinHeight = 26;
        Avalonia.Automation.AutomationProperties.SetName(_idePill, "IDE bridge");
        _idePill.Click += (_, _) => ShowIdeMenu(_idePill);
        UpdateIdePill();
        _splitButton = Kit.IconButton(Icons.Diff, "Split view: show two views at once", () => SetSplit(!_split));
        var detach = Kit.IconButton(Icons.Computer, "Detach this view into its own window", DetachSelected);
        SizeChanged += (_, args) =>
        {
            if ((args.PreviousSize.Width < 560) != (args.NewSize.Width < 560)) UpdateIdePill();
            // Narrow panels keep the utility selector wide enough; split and detach return with room.
            _splitButton.IsVisible = detach.IsVisible = args.NewSize.Width >= 420;
        };
        var actions = Kit.Row(0, _idePill, _splitButton, detach, Kit.IconButton(Icons.Chevron, "Hide the workspace", () => CollapseRequested?.Invoke(), Kit.ShortcutText("J")));
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        var divider = new Border { Height = 1 };
        divider.Res(Border.BackgroundProperty, "BorderBrush");
        var primary = new[] { WorkspaceSurface.Terminal, WorkspaceSurface.Changes, WorkspaceSurface.Files, WorkspaceSurface.Activity };
        for (var index = 0; index < primary.Length; index++)
        {
            var surface = primary[index];
            var shortcut = "Ctrl+Shift+" + (index + 1);
            var button = Kit.Button(SurfaceName(surface), () => Select(surface), "tab", SurfaceIcon(surface), "Open " + SurfaceName(surface) + " utility", shortcut);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Padding = new Thickness(8, 3); button.Margin = new Thickness(1); button.MinHeight = 28;
            Avalonia.Automation.AutomationProperties.SetName(button, "Open " + SurfaceName(surface) + " utility");
            _quickButtons[surface] = button; _quickSwitches.Children.Add(button);
            var binding = new KeyBinding { Gesture = new KeyGesture((Key)((int)Key.D1 + index), KeyModifiers.Control | KeyModifiers.Shift),
                Command = new RelayCommand(() => { _window.SetPanelOpen(true); Select(surface); }) };
            KeyBindings.Add(binding);
        }
        _quickSwitches.SizeChanged += (_, args) => _quickSwitches.Columns = args.NewSize.Width >= 480 ? 4 : 2;
        // The selector owns utility navigation. Keyboard shortcuts remain available.
        var top = Kit.Column(0, header, _artifactNotice, divider);
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(BuildBody());
        Content = layout;

        _workspace.SessionChanged += () =>
        {
            ResetObservedPagesIfScopeChanged();
            QueueArtifactCapture();
            BuildStrip(); // keeps the LIVE badge in step with the run
            if (!_workspace.IsRunning) foreach (var terminal in _agentTerminals.Values) terminal.MarkEnded();
            RefreshSoon();
        };
        _workspace.Timeline.CollectionChanged += (_, _) => RefreshSoon();
        _workspace.Messages.CollectionChanged += (_, _) => { if (_workspace.Settings.LiveView == Trex.Core.Settings.LiveViewMode.Detailed) RefreshSoon(); };
        _workspace.PendingAttachments.CollectionChanged += (_, _) => RefreshSoon();
        _workspace.RequestFinished += OnRequestFinished;
        _shownProject = _workspace.Project?.Path;
        _workspace.ProjectChanged += OnProjectChanged;
        _window.Closed += (_, _) =>
        {
            _workspace.RequestFinished -= OnRequestFinished;
            _artifactClosed = true;
            _artifactScope.Cancel();
            _artifactScope.Dispose();
            ShowPreview(null);
        };
        _workspace.ConnectionsChanged += RefreshSoon;
        _workspace.SettingsChanged += RefreshSoon;
        _workspace.AgentActivityReceived += ObserveAgentActivity;
        if (_workspace.Settings.AdditionalData?.TryGetValue("workspace_utility", out var saved) == true
            && saved.ValueKind == System.Text.Json.JsonValueKind.String && Enum.TryParse<WorkspaceSurface>(saved.GetString(), out var utility)
            && _surfaces.ContainsKey(utility))
        {
            _selected = utility;
            if (_surfaces[utility] is RuntimeActivityView runtime) runtime.SetTab(utility.ToString());
        }
        ShowPreview(null);
        Refresh();
        if (_workspace.Settings.AdditionalData?.TryGetValue("workspace_split", out var split) == true && split.ValueKind == System.Text.Json.JsonValueKind.String
            && Enum.TryParse<WorkspaceSurface>(split.GetString(), out var lower) && _surfaces.ContainsKey(lower)) { _selected2 = lower; SetSplit(true); }
    }

    /// <summary>Panel width mode, set by the window: the expand button shows what pressing it does.</summary>
    private bool _isWide;

    private string? _shownProject;

    /// <summary>
    /// ProjectChanged fires both when another project opens and when the current project's settings are saved (its model, team or
    /// instructions). Only a different project clears the previews, the recent-file tabs and the observed pages; a settings write
    /// refreshes the file tree and leaves what the user is looking at in place.
    /// </summary>
    private void OnProjectChanged()
    {
        _treeProject = null;
        var project = _workspace.Project?.Path;
        if (!string.Equals(project, _shownProject, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            _shownProject = project;
            _recentPreviewFiles.Clear();
            ResetArtifactPreviews();
            ShowPreview(null);
            ResetObservedPages();
        }
        RefreshSoon();
    }

    public void SetExpanded(bool expanded)
    {
        _isWide = expanded;
        _expandButton.Content = Kit.Icon(Icons.Expand, 16);
        Avalonia.Automation.AutomationProperties.SetName(_expandButton, expanded ? "Narrower panel" : "Wider panel");
        ToolTip.SetTip(_expandButton, expanded ? "Narrower panel" : "Wider panel");
    }

    private void RefreshSoon()
    {
        if (_pending) return;
        _pending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _pending = false; Refresh(); }, TimeSpan.FromMilliseconds(300));
    }

    public void Refresh()
    {
        using var perfTiming = PerfDiagnostics.Time("panel.refresh");
        PerfDiagnostics.Mark("panel.refresh");
        BuildFiles();
        if (!_showingDiff) BuildChanges();
        if (_selected == WorkspaceSurface.Files) BuildTree();
        if (_selected == WorkspaceSurface.Connections) BuildConnections();
        BuildStrip();
    }

    public void ShowRuntimeEvidence(string eventId)
    {
        Select(WorkspaceSurface.Activity);
        if (_surfaces[WorkspaceSurface.Activity] is RuntimeActivityView runtime) runtime.RevealEvidence(eventId);
    }

    // ------------------------------------------------------------ surfaces

    /// <summary>Surfaces with something in them, most useful first.</summary>
    public IReadOnlyList<WorkspaceIndicator> Indicators() =>
        WorkspaceSurfaces.Visible(_workspace.Session, _workspace.IsRunning, BrowserTabs().Count + _pendingUrls.Count, TerminalTabs().Count, _previewUsed, _fileCount)
            .Select(item => new WorkspaceIndicator(item.Surface, SurfaceName(item.Surface), item.Surface switch
            {
                WorkspaceSurface.Changes => Icons.Diff, WorkspaceSurface.Browser => Icons.Globe, WorkspaceSurface.Terminal => Icons.Terminal,
                WorkspaceSurface.Preview => Icons.Eye, WorkspaceSurface.Files => Icons.File, _ => Icons.Pulse,
            }, item.Count)).ToList();

    private static string SurfaceName(WorkspaceSurface surface) => surface switch
    {
        WorkspaceSurface.Changes => "Changes", WorkspaceSurface.Browser => "Browser", WorkspaceSurface.Terminal => "Terminal", WorkspaceSurface.Preview => "Preview",
        WorkspaceSurface.Files => "Files", WorkspaceSurface.Connections => "Connections", WorkspaceSurface.Activity => "Activity", _ => surface.ToString(),
    };

    /// <summary>The header has one selected utility. Counts stay discoverable inside the grouped selector.</summary>
    private void BuildStrip()
    {
        var live = _workspace.IsRunning && _selected is WorkspaceSurface.Preview or WorkspaceSurface.Browser;
        if (_headerSurface != _selected || _headerLive != live)
        {
            _headerSurface = _selected;
            _headerLive = live;
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            content.Children.Add(Kit.Icon(SurfaceIcon(_selected), 16));
            var name = Kit.Text(SurfaceName(_selected), "body");
            name.FontWeight = FontWeight.SemiBold;
            // Live indicator: the preview or browser is showing work that is still being made.
            Control label = live ? Kit.Row(6, name, Kit.Badge("LIVE", Tone.Success)) : name;
            Grid.SetColumn(label, 1); content.Children.Add(label);
            var arrow = Kit.Icon(Icons.ChevronDown, 12);
            Grid.SetColumn(arrow, 2); content.Children.Add(arrow);
            _surfacePicker.Content = content;
            ToolTip.SetTip(_surfacePicker, "More utilities: agents, memory, usage, graph, problems and tools");
        }
        foreach (var pair in _quickButtons) pair.Value.Classes.Set("active", pair.Key == _selected);
        // "Preview live output" is a pointer to the preview. Inside the preview it only repeats the file name, so it gives its row back.
        _artifactNotice.IsVisible = _artifactNotice.Content is not null && _selected != WorkspaceSurface.Preview;
        UpdateIdePill();
        if (!ReferenceEquals(_host.Content, _surfaces[_selected]))
        {
            // One control has one parent: if the lower view held it, the lower view moves on.
            if (ReferenceEquals(_host2.Content, _surfaces[_selected])) _host2.Content = null;
            _host.Content = _surfaces[_selected];
        }
        SyncSecondary();
        var indicators = string.Join(",", Indicators().Select(item => $"{item.Surface}:{item.Count}"));
        if (_lastIndicators != indicators) { _lastIndicators = indicators; IndicatorsChanged?.Invoke(); }
    }

    private static string SurfaceIcon(WorkspaceSurface surface) => surface switch
    {
        WorkspaceSurface.Terminal => Icons.Terminal, WorkspaceSurface.Activity => Icons.Pulse,
        WorkspaceSurface.Changes => Icons.Diff, WorkspaceSurface.Agents => Icons.Agent,
        WorkspaceSurface.Memory => Icons.Room, WorkspaceSurface.Usage => Icons.Graph,
        WorkspaceSurface.Graph => Icons.Graph, WorkspaceSurface.Problems => Icons.Alert,
        WorkspaceSurface.Files => Icons.Folder, WorkspaceSurface.Tools => Icons.Tool,
        WorkspaceSurface.Browser => Icons.Globe, WorkspaceSurface.Preview => Icons.Eye,
        _ => Icons.Plug,
    };

    /// <summary>Shows one surface (from the strip, the rail, More or other pages).</summary>
    public void Select(WorkspaceSurface surface)
    {
        using var perfTiming = PerfDiagnostics.Time("panel.select." + surface);
        if (!_surfaces.ContainsKey(surface)) return;
        if (surface == WorkspaceSurface.Preview && _previewVideo?.PlaybackState == "Closed" && _selectedFile is { } selected)
            ShowPreview(selected, _previewReadPath);
        _selected = surface;
        _workspace.Settings.AdditionalData ??= new();
        var value = surface.ToString();
        if (!_workspace.Settings.AdditionalData.TryGetValue("workspace_utility", out var previous)
            || previous.ValueKind != System.Text.Json.JsonValueKind.String || previous.GetString() != value)
        {
            _workspace.Settings.AdditionalData["workspace_utility"] = System.Text.Json.JsonSerializer.SerializeToElement(value);
            _workspace.SaveSettings();
        }
        if (_surfaces[surface] is RuntimeActivityView runtime) runtime.SetTab(surface.ToString());
        if (surface == WorkspaceSurface.Browser) OpenPendingPages();
        if (surface == WorkspaceSurface.Files) BuildTree();
        if (surface == WorkspaceSurface.Connections) BuildConnections();
        if (surface == WorkspaceSurface.Changes && !_showingDiff) BuildChanges();
        BuildStrip();
        FocusTerminal();
    }

    public void ReadTerminalOutput()
    {
        Select(WorkspaceSurface.Terminal);
        if (_terminalTabs.SelectedItem is TabItem { Content: TerminalTab terminal }) terminal.ShowOutput();
    }

    private void FocusTerminal()
    {
        if (_selected == WorkspaceSurface.Terminal && _terminalTabs.SelectedItem is TabItem { Content: TerminalTab terminal }) terminal.FocusInput();
    }

    private Button _idePill = null!;

    /// <summary>Compact status of the editor T-Rex uses for "Open in editor": the chosen one, or the first one found. Previews always stay inside T-Rex.</summary>
    private void UpdateIdePill()
    {
        var editors = _workspace.Editors();
        var current = _workspace.PreferredEditor;
        var label = current is null ? (editors.Count == 0 ? "No IDE found" : "IDE") : current.Name;
        var shortLabel = label.Replace("Visual Studio Code", "VS Code");
        // In a narrow panel only the icon is shown, so the selector, the LIVE badge and the buttons all stay visible. The tooltip names the IDE.
        _idePill.Content = Bounds.Width is > 0 and < 560 ? Kit.Icon(Icons.Keyboard, 14) : Kit.Row(5, Kit.Icon(Icons.Keyboard, 12), Kit.Text(shortLabel, "caption").Trimmed(96));
        ToolTip.SetTip(_idePill, current is null ? "No supported IDE was detected (VS Code, Antigravity, Cursor and others). Previews stay in T-Rex."
            : $"{current.Name} is connected for Open in editor. Previews stay in T-Rex. Click to choose another IDE.");
        Avalonia.Automation.AutomationProperties.SetName(_idePill, "IDE bridge: " + label);
    }

    private void ShowIdeMenu(Button anchor)
    {
        var menu = new ContextMenu();
        var editors = _workspace.Editors();
        var preferred = _workspace.Settings.PreferredEditor;
        menu.Items.Add(new MenuItem { Header = "IDE bridge (opens files from T-Rex)", IsEnabled = false });
        var auto = new MenuItem { Header = "Automatic (first one found)", ToggleType = MenuItemToggleType.Radio, IsChecked = preferred.Length == 0 };
        auto.Click += (_, _) => { _workspace.Settings.PreferredEditor = ""; _workspace.SaveSettings(); UpdateIdePill(); };
        menu.Items.Add(auto);
        foreach (var editor in editors)
        {
            var captured = editor;
            var item = new MenuItem { Header = editor.Name + (editor.Version.Length > 0 ? " · " + editor.Version : ""), ToggleType = MenuItemToggleType.Radio, IsChecked = preferred == editor.Id };
            item.Click += (_, _) => { _workspace.Settings.PreferredEditor = captured.Id; _workspace.SaveSettings(); UpdateIdePill(); _window.Toast("IDE selected", captured.Name + " opens files from T-Rex. Previews stay here.", ToastKind.Success); };
            menu.Items.Add(item);
        }
        if (editors.Count == 0) menu.Items.Add(new MenuItem { Header = "No IDE detected on this computer", IsEnabled = false });
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage in Agents..." };
        manage.Click += (_, _) => _window.Navigate("agents");
        menu.Items.Add(manage);
        menu.Open(anchor);
    }

    private void ShowMore(Button anchor)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            return item;
        }
        var counts = Indicators().ToDictionary(item => item.Surface, item => item.Count);
        void Group(string title, params WorkspaceSurface[] surfaces)
        {
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
            foreach (var surface in surfaces)
            {
                var selected = surface;
                var count = counts.GetValueOrDefault(surface);
                var entry = Item(SurfaceName(surface) + (count > 0 ? $"  ·  {count}" : ""), () =>
                {
                    if (selected == WorkspaceSurface.Preview) _previewUsed = true;
                    Select(selected);
                });
                entry.Icon = Kit.Icon(SurfaceIcon(surface), 16);
                menu.Items.Add(entry);
            }
        }
        Group("WORKSPACE", WorkspaceSurface.Activity, WorkspaceSurface.Terminal, WorkspaceSurface.Changes, WorkspaceSurface.Files);
        menu.Items.Add(new Separator());
        Group("INTELLIGENCE", WorkspaceSurface.Agents, WorkspaceSurface.Memory, WorkspaceSurface.Tools, WorkspaceSurface.Usage, WorkspaceSurface.Graph, WorkspaceSurface.Problems);
        menu.Items.Add(new Separator());
        Group("RESOURCES", WorkspaceSurface.Browser, WorkspaceSurface.Preview, WorkspaceSurface.Connections);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("New browser tab", () => OpenWeb(new Uri("about:blank"))));
        if (_workspace.Project is not null) menu.Items.Add(Item("New terminal", OpenTerminal));
        menu.Items.Add(new Separator());
        // The wider-panel switch keeps working after its header button was removed from beside the window controls.
        menu.Items.Add(Item(_isWide ? "Narrower panel" : "Wider panel", () => ExpandRequested?.Invoke()));
        menu.Items.Add(Item("Open in its own window", () => PopOutRequested?.Invoke()));
        anchor.ContextMenu?.Close();
        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    private List<TabItem> BrowserTabs() => _browserItems;
    private List<TabItem> TerminalTabs() => _terminalItems;

    private static void Reset(TabControl tabs, List<TabItem> items, TabItem? selected)
    {
        tabs.ItemsSource = null;
        // Never mutate an already bound plain List: its changing Count can corrupt
        // Avalonia's item-container removal bookkeeping during a source reset.
        tabs.ItemsSource = items.ToArray();
        if (selected is not null) tabs.SelectedItem = selected;
    }

    /// <summary>Opens a file in Preview (used by Files and by other pages).</summary>
    public void Open(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            var root = _workspace.Session?.Project ?? _workspace.Project?.Path;
            if (string.IsNullOrWhiteSpace(root) || !Trex.Core.Projects.ProjectScanner.IsInside(root, path))
            {
                _window.Toast("Preview unavailable", "This file reference does not resolve inside the current workspace.", ToastKind.Info);
                return;
            }
            path = Path.GetFullPath(Path.Combine(root, path));
        }
        _manualPreview = true;
        _pinnedVersion = false;
        var cached = CanReadArtifacts && _artifactCaptures.TryGetValue(path, out var captured) ? captured.Versions.FirstOrDefault() : null;
        ShowPreview(path, cached?.File);
        _ = LoadSavedPreviewTimelineAsync(path, _previewCancellation!.Token);
        _previewUsed = true;
        _window.ShowSurface(WorkspaceSurface.Preview);
    }

    /// <summary>Opens a user-chosen HTTPS site in a separate embedded browser tab.</summary>
    public WebPreview? OpenWeb(Uri uri, bool observed = false)
    {
        if (!Trex.Core.Runtime.PreviewPolicy.IsAllowedWebTab(uri)) return null;
        var tabs = BrowserTabs();
        if (tabs.Count >= 8) { _window.Toast("Browser tab limit", "Close a browser tab before opening another preview.", ToastKind.Info); return null; }
        var web = new WebPreview(_window, browseWeb: true, agentObserved: observed);
        var title = uri.Host.Length > 0 ? uri.Host : "New tab";
        var tab = new TabItem { Content = web, MinWidth = 80 };
        tab.Header = Kit.Row(4, Kit.Text(title, "small"), Kit.IconButton(Icons.Close, "Close " + title, () =>
        {
            tabs.Remove(tab);
            Reset(_browserTabs, tabs, null);
            if (tabs.Count == 0 && _selected == WorkspaceSurface.Browser) _selected = WorkspaceSurface.Activity;
            BuildStrip();
        }));
        tabs.Add(tab);
        Reset(_browserTabs, tabs, tab);
        web.Show(uri, null);
        Select(WorkspaceSurface.Browser);
        return web;
    }

    /// <summary>The page the person sees in the browser surface: the selected browser tab.</summary>
    internal WebPreview? ActiveBrowser() => _browserTabs.SelectedItem is TabItem { Content: WebPreview page } ? page : BrowserTabs().Select(tab => tab.Content).OfType<WebPreview>().LastOrDefault();

    /// <summary>Closes the selected browser tab (agents use it to tidy up after themselves).</summary>
    internal bool CloseActiveBrowser()
    {
        var tabs = BrowserTabs();
        if (_browserTabs.SelectedItem is not TabItem tab || !tabs.Remove(tab)) return false;
        Reset(_browserTabs, tabs, null);
        if (tabs.Count == 0 && _selected == WorkspaceSurface.Browser) _selected = WorkspaceSurface.Activity;
        BuildStrip();
        return true;
    }

    /// <summary>Opens a terminal tab and types the command into it, where the person can watch it and stop it.</summary>
    internal bool RunCommandInTerminal(string command)
    {
        var before = TerminalTabs().Count;
        OpenTerminal();
        if (TerminalTabs().Count <= before || _terminalTabs.SelectedItem is not TabItem { Content: TerminalTab terminal }) return false;
        _ = terminal.RunAsync(command);
        return true;
    }

    internal void OpenToolTab(string title, Control content)
    {
        var tabs = BrowserTabs();
        if (tabs.Count >= 8) { _window.Toast("Tab limit", "Close a tab before opening another tool.", ToastKind.Info); return; }
        var tab = new TabItem { Content = content, MinWidth = 80 };
        tab.Header = Kit.Row(4, Kit.Text(title, "small"), Kit.IconButton(Icons.Close, "Close " + title, () =>
        {
            tabs.Remove(tab);
            Reset(_browserTabs, tabs, null);
            if (tabs.Count == 0 && _selected == WorkspaceSurface.Browser) _selected = WorkspaceSurface.Activity;
            BuildStrip();
        }));
        tabs.Add(tab);
        Reset(_browserTabs, tabs, tab);
        Select(WorkspaceSurface.Browser);
    }

    private void OpenPendingPages()
    {
        RefreshBrowserOffers();
    }

    /// <summary>Runs a program inside a new in-app terminal tab. Output and prompts stay visible and cancellable here.</summary>
    public bool RunInTerminal(string program, IReadOnlyList<string> arguments, Action? finished = null)
    {
        var before = TerminalTabs().Count;
        OpenTerminal();
        if (TerminalTabs().Count <= before || _terminalTabs.SelectedItem is not TabItem { Content: TerminalTab terminal }) return false;
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        var command = OperatingSystem.IsWindows()
            ? "& " + Quote(program) + string.Concat(arguments.Select(argument => " " + Quote(argument)))
            : "'" + program.Replace("'", "'\\''") + "'" + string.Concat(arguments.Select(argument => " '" + argument.Replace("'", "'\\''") + "'"));
        _ = terminal.RunAsync(command).ContinueWith(_ => { if (finished is not null) Avalonia.Threading.Dispatcher.UIThread.Post(finished); }, TaskScheduler.Default);
        return true;
    }

    public void OpenTerminal()
    {
        var tabs = TerminalTabs();
        if (tabs.Count >= 8) return;
        // Number only the user's shells. The Production monitor and observed command tabs share this list,
        // so counting tabs would call the first shell "Terminal 2" and could repeat a name after a close.
        var title = "Terminal " + (++_terminalSerial);
        var terminal = new TerminalTab(_window);
        var tab = new TabItem { Content = terminal };
        tab.Header = Kit.Row(4, Kit.Text(title, "small"), Kit.IconButton(Icons.Close, "Close " + title, () =>
        {
            terminal.Close();
            tabs.Remove(tab);
            Reset(_terminalTabs, tabs, null);
            if (tabs.Count == 0 && _selected == WorkspaceSurface.Terminal) _selected = WorkspaceSurface.Activity;
            BuildStrip();
        }));
        tabs.Add(tab);
        Reset(_terminalTabs, tabs, tab);
        Select(WorkspaceSurface.Terminal);
    }

    /// <summary>
    /// Agent browser pages and commands become Browser and Terminal entries. The panel does not jump to them
    /// (the user may be reading something else) and pages load only when Browser is opened.
    /// </summary>
    private void ObserveAgentActivity(string agent, AgentActivity activity)
    {
        if (_workspace.Settings.LiveView == Trex.Core.Settings.LiveViewMode.Off) return;
        if (activity.Surface == AgentSurface.Browser && activity.Url is { } url &&
            Trex.Core.Runtime.PreviewPolicy.IsAllowedWebTab(url))
        {
            OfferWebPreview(url);
            return;
        }
        if (activity.Surface != AgentSurface.Terminal) return;
        if (activity.Kind is ActivityKind.Output or ActivityKind.ToolFinished)
            foreach (var candidate in Trex.Core.Runtime.LocalPreviewDiscovery.Candidates(activity.Text)) OfferWebPreview(candidate);
        if (!_agentTerminals.TryGetValue(activity.Id, out var terminal))
        {
            if (activity.Kind != ActivityKind.ToolStarted) return;
            var tabs = TerminalTabs();
            // Leave one slot for a user's shell; observing agents must not block typing.
            if (tabs.Count >= 8 || tabs.Count >= 7 && !tabs.Any(item => item.Content is TerminalTab)) return;
            var selected = _terminalTabs.SelectedItem as TabItem;
            terminal = new ObservedTerminalTab(agent, activity.WorkingDirectory, activity.Text);
            _agentTerminals[activity.Id] = terminal;
            var tab = new TabItem { Content = terminal };
            tab.Header = Kit.Row(4, Kit.Text(CommandText.Title(activity.Text), "small").Trimmed(140), Kit.IconButton(Icons.Close, "Close command tab", () =>
            {
                _agentTerminals.Remove(activity.Id);
                tabs.Remove(tab);
                Reset(_terminalTabs, tabs, null);
                if (tabs.Count == 0 && _selected == WorkspaceSurface.Terminal) _selected = WorkspaceSurface.Activity;
                BuildStrip();
            }));
            tabs.Add(tab);
            Reset(_terminalTabs, tabs, selected ?? tab);
            BuildStrip();
        }
        terminal.Observe(activity);
    }

    // ---------------------------------------------------------------- files

    private void BuildFiles()
    {
        _files.Children.Clear();
        _files.Children.Add(Kit.Button("Preview local file", () => _ = ChoosePreviewAsync(), "subtle", Icons.Folder));
        var session = _workspace.Session;
        var pending = _workspace.PendingAttachments.ToList();
        var attached = _workspace.LastAttachments;
        var changes = session?.Changes.ToList() ?? [];
        var reports = session is null ? [] : ArtifactDelivery.Files(session)
            .Concat(session.Artifacts.Where(item => item.Kind is ArtifactKind.Report or ArtifactKind.Patch))
            .Where(item => File.Exists(item.Path)).ToList();
        _fileCount = pending.Concat(attached.Select(item => item.Path)).Concat(reports.Select(item => item.Path)).Concat(_recentPreviewFiles.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        if (_recentPreviewFiles.Count > 0)
        {
            _files.Children.Add(Kit.Text("Recently previewed · this window only", "caption"));
            foreach (var path in _recentPreviewFiles.Where(File.Exists)) _files.Children.Add(FileRow(path, "Local preview", diff: false));
        }
        if (pending.Count + attached.Count + reports.Count == 0) return;
        if (pending.Count > 0)
        {
            _files.Children.Add(Kit.Text("Ready to send", "caption"));
            foreach (var path in pending) _files.Children.Add(FileRow(path, AttachmentService.KindLabel(AttachmentService.Classify(path)), diff: false));
        }
        if (attached.Count > 0)
        {
            _files.Children.Add(Kit.Text("Attached to this request", "caption"));
            foreach (var item in attached) _files.Children.Add(FileRow(item.Path, AttachmentService.KindLabel(item.Kind) + (item.Note.Length > 0 ? " - " + item.Note : ""), diff: false));
        }
        if (reports.Count > 0)
        {
            _files.Children.Add(Kit.Text("Outputs", "caption"));
            foreach (var report in reports) _files.Children.Add(FileRow(report.Path, report.Detail.Length > 0 ? report.Detail : report.Kind.ToString(), diff: false, save: session?.Projectless == true));
        }
    }

    private Control FileRow(string path, string detail, bool diff, string? relative = null, bool save = false)
    {
        var name = Kit.Text(relative ?? Path.GetFileName(path), "body").Trimmed(240);
        var open = new Button { Content = Kit.Column(0, name, Kit.Text(detail, "caption").Trimmed(240)), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        open.Classes.Add("subtle");
        open.Click += (_, _) => Open(path);
        ToolTip.SetTip(open, "Preview");
        Avalonia.Automation.AutomationProperties.SetName(open, "Preview " + Path.GetFileName(path));
        var buttons = Kit.Row(0,
            diff && relative is not null ? Kit.IconButton(Icons.Diff, "Show changes", () => _ = ShowFileDiffAsync(relative)) : null,
            save ? Kit.Button("Save as", () => _ = SaveOutputAsync(path), "subtle") : null,
            File.Exists(path) ? Kit.IconButton(Icons.External, "Open with the default app", () => OpenExternally(path)) : null,
            File.Exists(path) || Directory.Exists(Path.GetDirectoryName(path)) ? Kit.IconButton(Icons.Folder, "Show in folder", () => Reveal(path)) : null);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(open);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    public async Task SaveOutputAsync(string source, string? suggestedName = null)
    {
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save output", SuggestedFileName = suggestedName ?? Path.GetFileName(source) });
        if (file?.TryGetLocalPath() is not { } destination) return;
        try
        {
            Trex.Core.Memory.MemorySelectedFiles.DemandRegular(source);
            if (SessionStore.SamePath(source, destination)) return;
            File.Copy(source, destination, overwrite: false);
            _window.Toast("Output saved", Path.GetFileName(destination), ToastKind.Success);
        }
        catch (Exception ex) { _window.Toast("Could not save output", ex.Message, ToastKind.Error); }
    }

    private void OpenExternally(string path)
    {
        _ = OpenExternallyAsync(path);
    }

    private void Reveal(string path)
    {
        try { _workspace.Core.Platform.RevealInFileManager(path); }
        catch (Exception ex) { _window.Toast("Could not show the folder", ex.Message, ToastKind.Error); }
    }

    // -------------------------------------------------------------- preview

    private void ShowWeb(Uri? uri, Control header)
    {
        _web ??= new WebPreview(_window);
        if (_webPage is null)
        {
            _webPage = new DockPanel { Margin = new Thickness(16) };
            DockPanel.SetDock(_webHeader, Dock.Top);
            _webHeader.Margin = new Thickness(0, 0, 0, 8);
            _webPage.Children.Add(_webHeader);
            _webPage.Children.Add(_web);
        }
        _webHeader.Content = header;
        _preview.Content = _webPage;
        if (uri is null) return;
        // A page inside the project opens through T-Rex's local server: browsers block JavaScript modules and fetch() from file://.
        if (uri.IsFile && _window.Workspace.Project is { } project && Trex.Core.Projects.ProjectScanner.IsInside(project.Path, uri.LocalPath)
            && _window.Workspace.LocalServer(project.Path) is { } server)
        {
            var relative = Path.GetRelativePath(project.Path, uri.LocalPath);
            _web.Show(server.UrlFor(relative), null);
            return;
        }
        _web.Show(uri, uri.IsFile ? Path.GetDirectoryName(uri.LocalPath) : null);
    }

    // ------------------------------------------------------------- computer

    private void BuildComputer()
    {
        _computerControls.Children.Clear();
        _computerLog.Children.Clear();
        _computerLog.IsVisible = _workspace.Settings.LiveView != Trex.Core.Settings.LiveViewMode.Off;
        var engine = _workspace.Engine;
        var (state, tone) = engine is null ? ("Not running", Tone.Neutral) : engine.IsPaused ? ("Paused", Tone.Warning) : ("Working", Tone.Accent);
        _computerControls.Children.Add(Kit.Row(8, Kit.Text("Run", "subtitle"), Kit.Badge(state, tone)));
        if (_liveMode.Parent is Panel owner) owner.Children.Remove(_liveMode);
        _computerControls.Children.Add(Kit.Row(8, Kit.Text("Live detail", "caption"), _liveMode));
        if (engine is not null)
        {
            _computerControls.Children.Add(Kit.Wrap(
                engine.IsPaused
                    ? Kit.Button("Return control to T-Rex", () => { _workspace.Resume(); Refresh(); }, "primary", Icons.Play)
                    : Kit.Button("Pause", () => { _workspace.Pause(); Refresh(); }, "", Icons.Pause, "Agents finish their current step, then wait"),
                Kit.Button("Take control", () => { _workspace.Pause(); Refresh(); _window.Toast("Paused", "T-Rex paused the team. Work in your own apps, then press Resume.", ToastKind.Info); }, "", Icons.Keyboard, "Pause the team so you can work yourself"),
                Kit.Button("Stop", () => { _workspace.Cancel(); Refresh(); }, "danger", Icons.Stop)));
        }
        var intro = Kit.Text("Agents act through their own tools. Actions appear below; T-Rex asks before sensitive actions.", "small");
        intro.TextWrapping = TextWrapping.Wrap;
        _computerControls.Children.Add(intro);
        var entries = _workspace.Timeline.TakeLast(_workspace.Settings.LiveView == Trex.Core.Settings.LiveViewMode.Detailed ? 80 : 20).Reverse().ToList();
        if (entries.Count == 0) { _computerLog.Children.Add(Kit.Text("Actions appear here while the team works.", "caption")); return; }
        _computerLog.Children.Add(Kit.Text("Recent actions", "caption"));
        foreach (var entry in entries)
        {
            var tone2 = entry.Kind switch { TimelineKind.Failed => Tone.Danger, TimelineKind.Done => Tone.Success, TimelineKind.Warning or TimelineKind.Approval or TimelineKind.Input => Tone.Warning, _ => Tone.Neutral };
            var text = Kit.Text(Trex.Core.Runtime.Redactor.RedactPaths(entry.Text), "small");
            text.MaxLines = 3;
            text.TextWrapping = TextWrapping.Wrap;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
            row.Children.Add(Kit.Icon(Kit.ToneKeys(tone2).Icon, 12, Kit.ToneKeys(tone2).Foreground));
            var column = Kit.Column(0, text, Kit.Text(entry.At.ToLocalTime().ToString("HH:mm:ss"), "caption"));
            Grid.SetColumn(column, 1);
            row.Children.Add(column);
            _computerLog.Children.Add(row);
        }
        if (_workspace.Settings.LiveView == Trex.Core.Settings.LiveViewMode.Detailed)
        {
            _computerLog.Children.Add(Kit.Text("Tool actions", "caption"));
            foreach (var message in _workspace.Messages.Where(message => message.Type == MessageType.ToolEvent).TakeLast(40).Reverse())
                _computerLog.Children.Add(Kit.Text(Trex.Core.Runtime.Redactor.ForSharing($"{message.From}: {message.Text}"), "small"));
        }
    }
}
