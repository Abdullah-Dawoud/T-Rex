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
    private readonly Dictionary<WorkspaceSurface, Control> _surfaces = new();
    private WorkspaceSurface _selected = WorkspaceSurface.Activity;
    private readonly TabControl _browserTabs = new() { Padding = new Thickness(0) };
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
    private string? _selectedFile;
    private bool _previewUsed;
    // One web preview for the panel; it is moved between pages only through this fixed container.
    private WebPreview? _web;
    private readonly ContentControl _webHeader = new();
    private DockPanel? _webPage;
    private bool _pending;
    private readonly Button _runControl;
    private string _headerSignature = "";
    private readonly FittingRow _tabs = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _lastIndicators = "";

    /// <summary>The panel's Pause/Resume control, so a test can pin it to the workspace's own run controls.</summary>
    internal Button RunControl => _runControl;

    public event Action? CollapseRequested;
    public event Action? PopOutRequested;
    public event Action? ExpandRequested;
    /// <summary>Raised when the Browser surface is brought forward, so the window can offer the chat's side thread beside it.</summary>
    public event Action? BrowserShown;
    /// <summary>Raised when a surface appears, disappears or changes its count (the collapsed rail follows it).</summary>
    public event Action? IndicatorsChanged;

    public WorkspacePanel(MainWindow window)
    {
        _window = window;
        _workspace = window.Workspace;
        _artifactPreviewCache = new(Path.Combine(_workspace.Core.Platform.Paths.CacheRoot, "artifact-versions-v1"));
        _surfaces[WorkspaceSurface.Changes] = _diff;
        _surfaces[WorkspaceSurface.Files] = BuildFilesTab();
        _surfaces[WorkspaceSurface.Preview] = _preview;
        var browserPage = new DockPanel();
        var browserOffersScroll = new ScrollViewer { Content = _browserOffers, MaxHeight = 112,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(browserOffersScroll, Dock.Top);
        // The new-tab button sits in the tab strip itself, at its right end, instead of in a bar of its own above the tabs.
        var newTab = Kit.IconButton(Icons.Plus, "New tab", () => OpenWeb(new Uri("about:blank")));
        newTab.HorizontalAlignment = HorizontalAlignment.Right; newTab.VerticalAlignment = VerticalAlignment.Top; newTab.Margin = new Thickness(0, 2, 4, 0);
        browserPage.Children.Add(browserOffersScroll); browserPage.Children.Add(new Grid { Children = { _browserTabs, _browserStart, newTab } });
        BuildBrowserStart();
        _surfaces[WorkspaceSurface.Browser] = browserPage;
        RefreshBrowserOffers();
        _surfaces[WorkspaceSurface.Connections] = new ScrollViewer { Content = _connections };
        // Activity: the runtime activity view is the one Activity surface (who is working, run controls and the recent steps).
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
        // What agents run stands above the tabs: it is there whichever tab is open, and only while something runs.
        var running = new RunningWorkView(() => _workspace.RunningCommands, _workspace.StopRunningCommand) { Margin = new Thickness(8, 0, 8, 8) };
        _workspace.RuntimeChanged += RefreshCommandTabs;
        DockPanel.SetDock(terminalActions, Dock.Top); DockPanel.SetDock(running, Dock.Top);
        terminalPage.Children.Add(terminalActions); terminalPage.Children.Add(running); terminalPage.Children.Add(_terminalTabs);
        _surfaces[WorkspaceSurface.Terminal] = terminalPage;
        _terminalTabs.SelectionChanged += (_, _) => FocusTerminal();

        // Every everyday view is one click: a row of icons, the open one with its name. The rest, and what can be done with the panel, is under ⋯.
        _surfacePicker = new Button { Content = new TextBlock { Text = "•••", FontSize = 11, LetterSpacing = 1 }, Padding = new Thickness(6, 2), MinHeight = 28, MinWidth = 30, VerticalAlignment = VerticalAlignment.Center };
        _surfacePicker.Classes.Add("subtle");
        Avalonia.Automation.AutomationProperties.SetName(_surfacePicker, "More workspace utilities");
        ToolTip.SetTip(_surfacePicker, "More views: agents, memory, usage, problems, tools; split, detach and editor");
        _surfacePicker.Click += (_, _) => ShowMore(_surfacePicker);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(6, 5, 4, 5) };
        header.Children.Add(_tabs);
        _runControl = Kit.IconButton(Icons.Pause, "Pause the running request", ToggleRun);
        _runControl.IsVisible = false;
        var actions = Kit.Row(0, _runControl, _surfacePicker, Kit.IconButton(Icons.Chevron, "Hide the workspace", () => CollapseRequested?.Invoke(), Kit.ShortcutText("J")));
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        var divider = new Border { Height = 1 };
        divider.Res(Border.BackgroundProperty, "BorderBrush");
        // Four of them also answer to Ctrl+Shift+1-4.
        for (var index = 0; index < QuickSurfaces.Count; index++)
        {
            var surface = QuickSurfaces[index];
            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture((Key)((int)Key.D1 + index), KeyModifiers.Control | KeyModifiers.Shift),
                Command = new RelayCommand(() => { _window.SetPanelOpen(true); Select(surface); }) });
        }
        var top = Kit.Column(0, header, _artifactNotice, divider);
        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(BuildBody());
        Content = layout;

        _workspace.SessionChanged += () =>
        {
            var restoreChat = SwitchChatPanel();
            if (_shownSessionId != (_workspace.Session?.Id ?? ""))
            {
                _shownSessionId = _workspace.Session?.Id ?? "";
                // The files the panel carries belong to one chat. The captures were kept across a chat change, so a brand new chat opened
                // with the previous chats' file tabs and a LIVE or Final badge over a file this chat never produced.
                ResetArtifactPreviews();
                if (restoreChat is null) DropPreviewFromAnotherChat();
            }
            restoreChat?.Invoke();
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
        void SpinoRan() { if (_spinoTerminal is null) Avalonia.Threading.Dispatcher.UIThread.Post(ShowSpinoTerminal); }
        SpinoHost.Terminal.Changed += SpinoRan;
        _window.Closed += (_, _) => SpinoHost.Terminal.Changed -= SpinoRan;
        SpinoRan();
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
    }

    private string _shownSessionId = "";

    /// <summary>
    /// The preview belongs to the open chat. A file the previous chat produced is not this chat's file, and the LIVE badge over it describes a
    /// disk state that belongs to another conversation, so it goes when the chat changes. A file this chat produced, or one the person is
    /// looking at because this chat put it there, stays.
    /// </summary>
    private void DropPreviewFromAnotherChat()
    {
        if (_previewReadPath is not { Length: > 0 } path) return;
        var session = _workspace.Session;
        var produced = session is not null
            && _workspace.ConversationTurns().Any(turn => ArtifactDelivery.Files(turn).Any(item => Trex.Core.Sessions.SessionStore.SamePath(item.Path, path))
                || turn.Changes.Any(change => Trex.Core.Sessions.SessionStore.SamePath(change.Path, path)));
        if (produced) return;
        _previewReadPath = null;
        _previewTimelineSlot = null;
        _preview.Content = null;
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

    /// <summary>The views drawn as tabs in the panel's header, in order.</summary>
    internal static IReadOnlyList<WorkspaceSurface> EverydaySurfaces { get; } =
        [WorkspaceSurface.Activity, WorkspaceSurface.Graph, WorkspaceSurface.Browser, WorkspaceSurface.Files, WorkspaceSurface.Changes, WorkspaceSurface.Terminal, WorkspaceSurface.Preview];

    private Button Tab(WorkspaceSurface surface, bool active, bool live, int count)
    {
        var icon = Kit.Icon(SurfaceIcon(surface), 15, active ? "AccentBrush" : "Text2Brush");
        Control content = icon;
        if (active)
        {
            var name = Kit.Text(SurfaceName(surface), "small", "AccentBrush");
            name.FontWeight = FontWeight.SemiBold;
            name.VerticalAlignment = VerticalAlignment.Center;
            // Live: the preview or browser is showing work that is still being made.
            content = live ? Kit.Row(6, icon, name, Kit.Badge("LIVE", Tone.Success, "")) : Kit.Row(6, icon, name);
        }
        else if (count > 0 && surface is WorkspaceSurface.Changes or WorkspaceSurface.Files or WorkspaceSurface.Browser)
        {
            var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -4, 0), IsVisible = count > 0 };
            dot.Res(Border.BackgroundProperty, "AccentBrush");
            content = new Grid { Children = { icon, dot } };
        }
        var button = new Button { Content = content };
        button.Classes.Add("paneltab");
        button.Classes.Set("active", active);
        button.Click += (_, _) => { if (surface == WorkspaceSurface.Preview) _previewUsed = true; Select(surface); };
        var label = SurfaceName(surface) + (count > 0 ? $" ({count})" : "");
        Avalonia.Automation.AutomationProperties.SetName(button, "Show " + label);
        ToolTip.SetTip(button, label);
        return button;
    }

    /// <summary>The surfaces with a quick button and a Ctrl+Shift+number key, in key order.</summary>
    internal static IReadOnlyList<WorkspaceSurface> QuickSurfaces { get; } =
        [WorkspaceSurface.Terminal, WorkspaceSurface.Changes, WorkspaceSurface.Files, WorkspaceSurface.Activity];

    /// <summary>The key of a quick surface. The binding uses Control on every system.</summary>
    internal static string QuickShortcut(int index) => "Ctrl+Shift+" + (index + 1);

    internal static string SurfaceName(WorkspaceSurface surface) => surface switch
    {
        WorkspaceSurface.Changes => "Changes", WorkspaceSurface.Browser => "Browser", WorkspaceSurface.Terminal => "Terminal", WorkspaceSurface.Preview => "Preview",
        WorkspaceSurface.Files => "Files", WorkspaceSurface.Connections => "Connections", WorkspaceSurface.Activity => "Activity", _ => surface.ToString(),
    };

    /// <summary>The header has one selected utility. Counts stay discoverable inside the grouped selector.</summary>
    private void BuildStrip()
    {
        RefreshBrowserStart();
        SyncRunControl();
        // The header says "this panel refreshes itself", not "this file is unfinished": over a preview it speaks for the open file, so it never says
        // LIVE at the moment that file's own badge says Final. It never carries a tick either.
        var live = _selected switch
        {
            WorkspaceSurface.Preview => OpenFileMode().Live,
            WorkspaceSurface.Browser => _workspace.IsRunning,
            _ => false,
        };
        var counts = Indicators().ToDictionary(item => item.Surface, item => item.Count);
        var signature = $"{_selected}|{live}|{string.Join(',', counts.Select(pair => pair.Key + ":" + pair.Value))}";
        if (_headerSignature != signature)
        {
            _headerSignature = signature;
            _tabs.Children.Clear();
            // A view outside the everyday ones takes a place in the row while it is open, so the row always says what is on screen.
            foreach (var surface in EverydaySurfaces.Contains(_selected) ? EverydaySurfaces : [.. EverydaySurfaces, _selected])
            {
                if (surface == WorkspaceSurface.Preview && _selected != surface && !_previewUsed) continue;
                _tabs.Children.Add(Tab(surface, surface == _selected, live, counts.GetValueOrDefault(surface)));
            }
        }
        // "Preview live output" is a pointer to the preview. Inside the preview it only repeats the file name, so it gives its row back.
        _artifactNotice.IsVisible = _artifactNotice.Content is not null && _selected != WorkspaceSurface.Preview;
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

    /// <summary>
    /// Pause and Resume while a request runs. These are the run controls the panel offers, wired to the workspace's own
    /// pause and resume; a paused request shows Resume so the same control puts it back.
    /// </summary>
    private void SyncRunControl()
    {
        var running = _workspace.IsRunning;
        _runControl.IsVisible = running;
        if (!running) return;
        var paused = _workspace.Session?.Status == SessionStatus.Paused;
        _runControl.Content = Kit.Icon(paused ? Icons.Play : Icons.Pause, 16);
        var name = paused ? "Resume the running request" : "Pause the running request";
        ToolTip.SetTip(_runControl, name);
        Avalonia.Automation.AutomationProperties.SetName(_runControl, name);
    }

    private void ToggleRun()
    {
        if (!_workspace.IsRunning) return;
        if (_workspace.Session?.Status == SessionStatus.Paused) _workspace.Resume(); else _workspace.Pause();
        SyncRunControl();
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
        if (surface == WorkspaceSurface.Browser) { OpenPendingPages(); BrowserShown?.Invoke(); }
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

    /// <summary>The editor T-Rex opens files in: the chosen one, or the first one found. Previews always stay inside T-Rex.</summary>
    private MenuItem EditorMenu()
    {
        var menu = new MenuItem { Header = "Open files in: " + (_workspace.PreferredEditor?.Name ?? "no editor found"), Icon = Kit.Icon(Icons.Keyboard, 16) };
        var editors = _workspace.Editors();
        var preferred = _workspace.Settings.PreferredEditor;
        var auto = new MenuItem { Header = "Automatic (first one found)", ToggleType = MenuItemToggleType.Radio, IsChecked = preferred.Length == 0 };
        auto.Click += (_, _) => { _workspace.Settings.PreferredEditor = ""; _workspace.SaveSettings(); };
        menu.Items.Add(auto);
        foreach (var editor in editors)
        {
            var captured = editor;
            var item = new MenuItem { Header = editor.Name + (editor.Version.Length > 0 ? " · " + editor.Version : ""), ToggleType = MenuItemToggleType.Radio, IsChecked = preferred == editor.Id };
            item.Click += (_, _) => { _workspace.Settings.PreferredEditor = captured.Id; _workspace.SaveSettings(); _window.Toast("IDE selected", captured.Name + " opens files from T-Rex. Previews stay here.", ToastKind.Success); };
            menu.Items.Add(item);
        }
        if (editors.Count == 0) menu.Items.Add(new MenuItem { Header = "No IDE detected on this computer", IsEnabled = false });
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage in Agents..." };
        manage.Click += (_, _) => _window.Navigate("agents");
        menu.Items.Add(manage);
        return menu;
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
        menu.Items.Add(Item(_split ? "One view" : "Split: two views at once", () => SetSplit(!_split)));
        menu.Items.Add(Item(_isWide ? "Narrower panel" : "Wider panel", () => ExpandRequested?.Invoke()));
        menu.Items.Add(Item("This view in its own window", DetachSelected));
        menu.Items.Add(Item("Whole panel in its own window", () => PopOutRequested?.Invoke()));
        menu.Items.Add(EditorMenu());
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
        // Opening a file shows the file. Whether that is also the newest saved version is the byte comparison's answer, not a choice made here.
        ShowPreview(path);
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
        var name = Kit.Text(title, "small").Trimmed(140); name.VerticalAlignment = VerticalAlignment.Center;
        web.TitleChanged += text => { name.Text = text; ToolTip.SetTip(name, text); };
        var tab = new TabItem { Content = web, MinWidth = 80 };
        tab.Header = Kit.Row(4, name, Kit.IconButton(Icons.Close, "Close " + title, () =>
        {
            tabs.Remove(tab);
            Reset(_browserTabs, tabs, null);
            if (tabs.Count == 0 && _selected == WorkspaceSurface.Browser) _selected = WorkspaceSurface.Activity;
            BuildStrip();
        }));
        tabs.Add(tab);
        Reset(_browserTabs, tabs, tab);
        web.Show(uri, null);
        RefreshBrowserOffers();
        Select(WorkspaceSurface.Browser);
        return web;
    }

    /// <summary>The page the person sees in the browser surface: the selected browser tab.</summary>
    internal WebPreview? ActiveBrowser() => _browserTabs.SelectedItem is TabItem { Content: WebPreview page } ? page : BrowserTabs().Select(tab => tab.Content).OfType<WebPreview>().LastOrDefault();

    /// <summary>The pages open in the browser tabs, in order. A chat keeps these when the person goes to another chat.</summary>
    internal List<Uri> BrowserPages() => BrowserTabs().Select(tab => (tab.Content as WebPreview)?.Current).OfType<Uri>().ToList();

    internal WorkspaceSurface SelectedSurface => _selected;

    /// <summary>Closes every browser tab, so the next chat shows only its own pages.</summary>
    internal void CloseAllBrowsers()
    {
        var tabs = BrowserTabs();
        if (tabs.Count == 0) return;
        tabs.Clear();
        Reset(_browserTabs, tabs, null);
        if (_selected == WorkspaceSurface.Browser) _selected = WorkspaceSurface.Activity;
        BuildStrip();
    }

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

    /// <summary>Why New terminal did nothing. Agent commands also take tabs, so the user may not have opened eight.</summary>
    internal const string TerminalLimitText = "Eight terminal tabs are open, counting the ones agent commands opened. Close one before opening another terminal.";

    public void OpenTerminal()
    {
        var tabs = TerminalTabs();
        if (tabs.Count >= 8) { _window.Toast("Terminal tab limit", TerminalLimitText, ToastKind.Info); return; }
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
        RefreshCommandTabs();
    }

    /// <summary>A command the agent left running says so in its own tab until its program ends, and shows the last thing it printed.</summary>
    private void RefreshCommandTabs()
    {
        if (_agentTerminals.Count == 0) return;
        var running = _workspace.RunningCommands;
        foreach (var (id, terminal) in _agentTerminals) terminal.Follow(running.FirstOrDefault(command => id.EndsWith("/" + command.Id, StringComparison.Ordinal)));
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
            save ? Kit.Button("Save as", () => _ = SaveOutputAsync(SourceShownFor(path), Path.GetFileName(path)), "subtle") : null,
            File.Exists(path) ? Kit.IconButton(Icons.External, "Open with the default app", () => OpenExternally(path)) : null,
            File.Exists(path) || Directory.Exists(Path.GetDirectoryName(path)) ? Kit.IconButton(Icons.Folder, "Show in folder", () => Reveal(path)) : null);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(open);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    /// <summary>
    /// Where a save is asked for: the window's own file picker in the app. Replaced in a test, which has no picker, so the real Save Copy button can be
    /// driven end to end. Arguments are the suggested name and extension; the result is the chosen path, or null when the person cancels.
    /// </summary>
    internal Func<string, string, Task<string?>>? AskSavePath { get; set; }

    public async Task SaveOutputAsync(string source, string? suggestedName = null)
    {
        // The dialog opens where a person keeps their work: the project folder, or Downloads when there is no project. It used to open where the source
        // file lives, which for a saved output is T-Rex's own version store - so pressing Save without touching anything wrote the copy into a hidden
        // folder of hash-named files the person would never find.
        var name = Path.GetFileNameWithoutExtension(suggestedName ?? Path.GetFileName(source));
        var extension = Path.GetExtension(suggestedName ?? Path.GetFileName(source)).TrimStart('.');
        string? chosen;
        if (AskSavePath is { } ask) chosen = await ask(name, extension);
        else
        {
            IStorageFolder? start = null;
            if (SaveStartFolder(_workspace.Project?.Path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), source,
                    _workspace.Core.Platform.Paths.DataRoot, AppContext.BaseDirectory) is { } folder)
            {
                try { start = await _window.StorageProvider.TryGetFolderFromPathAsync(new Uri(folder)); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { start = null; }
            }
            var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save output",
                SuggestedStartLocation = start,
                // The picker adds the default extension when the name has none. A suggested name that already carried it was saved as "name.txt.txt".
                SuggestedFileName = name,
                DefaultExtension = extension,
            });
            chosen = file?.TryGetLocalPath();
        }
        if (chosen is null) return;
        var destination = ResolveSaveDestination(chosen, name, extension);
        try
        {
            Trex.Core.Memory.MemorySelectedFiles.DemandRegular(source);
            if (SessionStore.SamePath(source, destination)) return;
            // Every other save dialog asks before it replaces a file. This one refused after the fact, and the sentence was cut before it said why.
            if (File.Exists(destination) && !await _window.ConfirmAsync($"Replace {Path.GetFileName(destination)}?",
                    destination + " already exists. Replacing it cannot be undone.", "Replace", "Cancel")) return;
            File.Copy(source, destination, overwrite: true);
            // A toast lives five seconds: without a line in the log, a save that worked and a save that said nothing look the same afterwards.
            _workspace.Core.Log.Write("save_copy", new { destination });
            // The folder is part of where it went; a bare file name leaves the person looking for it.
            _window.Toast("Output saved", destination, ToastKind.Success);
        }
        catch (Exception ex)
        {
            _workspace.Core.Log.Write("save_copy_failed", new { destination, reason = ex.Message });
            // A plain sentence first, then the system's own words: the raw message alone named a file the person never typed.
            _window.Toast("Could not save output",
                $"T-Rex could not write {Path.GetFileName(destination)} into {Path.GetDirectoryName(destination)}. {ex.Message}", ToastKind.Error);
        }
    }

    /// <summary>
    /// Where a save dialog opens: the folder the file being saved lives in, then the project, then Downloads. Never T-Rex's own store of artifact
    /// versions, which is bookkeeping rather than the person's files, and never the application's own folder, which is where a session's working
    /// folder can point: pressing Save there put the person's copy among the dlls.
    /// </summary>
    internal static string? SaveStartFolder(string? projectPath, string? userProfile, string? sourcePath = null, string? artifactStore = null,
        string? appFolder = null)
    {
        var store = artifactStore is { Length: > 0 } ? Path.GetFullPath(artifactStore) : null;
        var app = appFolder is { Length: > 0 } ? Path.GetFullPath(appFolder) : null;
        bool Usable(string? folder) => folder is { Length: > 0 } && Directory.Exists(folder)
            && (store is null || !IsInside(folder, store)) && (app is null || !IsInside(folder, app));

        if (Usable(sourcePath is { Length: > 0 } source ? Path.GetDirectoryName(source) : null)) return Path.GetDirectoryName(sourcePath!)!;
        if (Usable(projectPath)) return Path.GetFullPath(projectPath!);
        if (userProfile is { Length: > 0 })
        {
            var downloads = Path.Combine(userProfile, "Downloads");
            if (Usable(downloads)) return downloads;
        }
        return null;

        static bool IsInside(string folder, string root)
        {
            var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            var rootFull = root.TrimEnd(Path.DirectorySeparatorChar);
            return full.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The picker appends the default extension to whatever was typed, so a person who typed a folder ("/tmp") gets "/tmp.txt" back and the save fails
    /// with a path they never typed. When the typed name, with that extension taken off, is an existing folder, the file goes inside it under the name the
    /// dialog suggested.
    /// </summary>
    internal static string ResolveSaveDestination(string chosen, string suggestedFileName, string extension)
    {
        var suffix = extension.Length > 0 ? "." + extension : "";
        if (suffix.Length > 0 && chosen.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var typed = chosen[..^suffix.Length];
            if (typed.Length > 0 && Directory.Exists(typed)) return Path.Combine(typed, suggestedFileName + suffix);
        }
        if (Directory.Exists(chosen)) return Path.Combine(chosen, suggestedFileName + suffix);
        return chosen;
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
}
