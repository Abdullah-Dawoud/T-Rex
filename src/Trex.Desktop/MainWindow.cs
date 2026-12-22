using System.IO.Pipes;
using System.Runtime.InteropServices;
using Trex.Core;
using Trex.Core.Updates;
using Trex.Core.Downloads;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Trex.Desktop;

/// <summary>
/// Application shell: navigation, top bar (project, team, search), the page
/// area, the live team panel, dialogs, toasts and keyboard shortcuts.
/// </summary>
public sealed partial class MainWindow : Window, IWorkspaceUi
{
    // A page's digit belongs to the page, not to its place in the sidebar: adding a page never renumbers another, and a
    // page with no free digit gets none rather than pushing the others along. Settings keeps "," as its only key.
    //
    // Live work left the sidebar because live work belongs in Home, so its digit went with it and the numbers were closed
    // up to run 1 to 8 down the list. A gap where an entry used to be reads as a bug: nothing on screen explains it, and
    // the muscle memory it would have protected is for a page that no longer exists.
    private static readonly Dictionary<string, Key> NavDigits = new()
    {
        ["home"] = Key.D1,
        ["projects"] = Key.D2,
        ["agents"] = Key.D3,
        ["skills"] = Key.D4,
        ["memory"] = Key.D5,
        ["connections"] = Key.D6,
        ["sessions"] = Key.D7,
        ["downloads"] = Key.D8,
    };

    /// <summary>
    /// The digit that opens a page, read by both the key handler and the number printed beside the sidebar entry, so
    /// the printed number is the key that actually opens it.
    /// </summary>
    internal static Key? NavShortcutKey(string id) => NavDigits.TryGetValue(id, out var key) ? key : null;

    /// <summary>
    /// The number printed beside a sidebar entry. A digit opens a page on its own, so it is printed on its own: the
    /// Ctrl+ form belongs to chords and used to sit beside a key nobody presses that way.
    /// </summary>
    internal static string? NavDigitLabel(string id) =>
        NavShortcutKey(id) is { } key ? ((int)key - (int)Key.D1 + 1).ToString() : null;

    /// <summary>The sidebar's own entries, so a test can read the number the app prints beside each one.</summary>
    internal IReadOnlyDictionary<string, Button> NavigationButtons => _navButtons;

    /// <summary>The page on screen, for tests that press a key and check where they landed.</summary>
    internal string CurrentPageId => _current?.Id ?? "";

    public static IReadOnlyList<string> PrimaryNavigation { get; } = Array.AsReadOnly(new[] { "home", "projects", "agents", "skills", "memory", "connections", "sessions", "settings", "downloads" });
    private readonly Workspace _workspace;
    private readonly Grid _root = new();
    private readonly Grid _shell = new();
    private readonly ContentControl _content = new();
    private readonly StackPanel _nav = new() { Spacing = 2 };
    private readonly Border _navHost = new();
    private readonly StackPanel _navBottom = new() { Spacing = 4 };
    private const double SidebarWidth = 246, SidebarRailWidth = 48;
    private bool _sidebarCollapsed;
    private Grid? _headerRow;
    private Button? _searchButton, _sidebarToggle, _homeNewChat;
    /// <summary>The top bar's search button: it goes rather than clipping when the page column gets narrow.</summary>
    private Button? _topSearch;
    private readonly List<TextBlock> _navLabels = [];
    private readonly List<Button> _navItemButtons = [];
    private const string SidebarCollapsedKey = "sidebar_collapsed";

    private bool ReadSidebarCollapsed() =>
        _workspace.Settings.AdditionalData?.TryGetValue(SidebarCollapsedKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.True;

    /// <summary>Click-only (never on hover): the sidebar becomes a 48 px icon rail, or opens again.</summary>
    internal void SetSidebarCollapsed(bool collapsed)
    {
        _sidebarCollapsed = collapsed;
        _workspace.Settings.AdditionalData ??= new();
        _workspace.Settings.AdditionalData[SidebarCollapsedKey] = System.Text.Json.JsonSerializer.SerializeToElement(collapsed);
        _workspace.SaveSettings();
        ApplySidebar();
    }

    internal bool SidebarCollapsed => _sidebarCollapsed;

    private Control? _navDefault;
    private string _previousPage = "home";

    /// <summary>
    /// Settings takes over the left sidebar: its section list replaces the usual buttons and chats, with a way back. On the narrow rail the
    /// usual sidebar stays, because a list of section names does not fit there.
    /// </summary>
    private void ApplySidebarContent()
    {
        if (_navDefault is null) return;
        if (SpinoShown)
        {
            var sidebar = _spinoSidebar ??= new SpinoSidebar(Page<SpinoPage>("spino"));
            sidebar.SetRail(_sidebarCollapsed);
            _navBody.Content = sidebar;
            return;
        }
        var settings = _current is SettingsPage page && !_sidebarCollapsed ? page : null;
        _navBody.Content = settings is null ? _navDefault : settings.SidebarView(() => Navigate(_previousPage is "settings" ? "home" : _previousPage));
    }

    // ── the two sides: T-Rex and Spino ────────────────────────────────────

    private readonly StackPanel _navTop = new() { Spacing = 0 };
    private readonly DockPanel _navFrame = new();
    private readonly ContentControl _navBody = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly List<(Button Button, bool Spino)> _faceButtons = [];
    private Control? _faceSwitch, _railFaceSwitch;
    private SpinoSidebar? _spinoSidebar;
    private string _lastTrexPage = "home";
    private bool _spinoFaceApplied;
    private WindowIcon? _trexIcon, _spinoIcon;

    /// <summary>True while the Spino side is on screen (its chat or its settings).</summary>
    internal bool SpinoShown => _current?.Id == "spino";

    /// <summary>The side lit in the switch at the top of the sidebar: "T-Rex" or "Spino".</summary>
    internal string BrandName => SpinoShown ? "Spino" : TrexInfo.DisplayName;

    internal IReadOnlyList<Button> FaceButtons => _faceButtons.Select(item => item.Button).Take(2).ToList();

    /// <summary>The Spino sidebar, once the Spino side has been shown.</summary>
    internal SpinoSidebar? SpinoSidebar => _spinoSidebar;

    /// <summary>Switches to Spino's side or back to T-Rex's, where the person left it.</summary>
    internal void ShowFace(bool spino)
    {
        if (spino == SpinoShown) return;
        if (spino) Navigate("spino");
        else Navigate(_pages.ContainsKey(_lastTrexPage) && _lastTrexPage != "spino" ? _lastTrexPage : "home");
    }

    private Control BuildFaceSwitch(bool vertical)
    {
        Button Face(bool spino)
        {
            var name = spino ? "Spino" : TrexInfo.DisplayName;
            // The switch is the brand: each side's own mark and name, so there is no second row that repeats them.
            var mark = new BrandMark(vertical ? 28 : 30, spino);
            var button = new Button { Content = vertical ? mark : Kit.Row(6, mark, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }) };
            button.Classes.Add("face");
            if (!vertical) button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Click += (_, _) => ShowFace(spino);
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, spino ? "Spino: voice and control of the whole computer" : "T-Rex: agents and code");
            _faceButtons.Add((button, spino));
            return button;
        }
        Panel buttons = vertical ? new StackPanel { Spacing = 2 } : new Avalonia.Controls.Primitives.UniformGrid { Rows = 1, Columns = 2 };
        buttons.Children.Add(Face(true));
        buttons.Children.Add(Face(false));
        var track = new Border { Child = buttons, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch };
        track.Classes.Add("faceTrack");
        if (vertical) track.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(track, "Switch between Spino and T-Rex");
        return track;
    }

    /// <summary>Puts the side's sidebar, name, logo, right panel and window icon in place after a page change.</summary>
    private void ApplyFace()
    {
        var spino = SpinoShown;
        foreach (var (button, forSpino) in _faceButtons) button.Classes.Set("active", forSpino == spino);
        _projectButton.IsVisible = !spino;
        if (spino != _spinoFaceApplied)
        {
            _spinoFaceApplied = spino;
            // A voice chat goes on on T-Rex's side too: only its own End button ends it. The orb stands for it meanwhile.
            if (!spino) SpinoHost.VoiceScreenShown = false;
            RestorePanel();
            try
            {
                _trexIcon ??= Icon;
                _spinoIcon ??= new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://T-Rex/Assets/spino-256.png")));
                Icon = spino ? _spinoIcon : _trexIcon;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UriFormatException) { }
        }
        ApplySidebar();
    }

    /// <summary>The right panel is T-Rex's workspace panel on both sides; a thread column or its own window keeps it instead.</summary>
    private void RestorePanel()
    {
        _panel.ShowSide(SpinoShown);
        if (_threadSlot is not null) return;
        if (_panelWindow is null) _sidePanel.Child = _panel;
    }

    private void ApplySidebar()
    {
        var rail = _sidebarCollapsed;
        var width = rail ? SidebarRailWidth : SidebarWidth;
        _navSlot.Width = width; _navHost.Width = width;
        ApplySidebarContent();
        _navHost.Padding = rail ? new Thickness(4, 12) : new Thickness(10, 12);
        foreach (var label in _navLabels) label.IsVisible = !rail;
        foreach (var button in _navItemButtons)
        {
            button.HorizontalContentAlignment = rail ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            button.Padding = rail ? new Thickness(0, 5) : new Thickness(9, 5);
        }
        // The Downloads row carries a 22 px activity indicator after its label. Hidden labels leave that indicator (and the row spacing) beside the
        // icon, which pushed the icon left of centre. In the rail the icon is alone in its row, like every other item.
        if (_downloadIndicator is not null) _downloadIndicator.IsVisible = !rail;
        if (_homeNewChat is not null) _homeNewChat.IsVisible = !rail;
        if (_sidebarList is not null) _sidebarList.IsVisible = !rail;
        if (_sidebarToggle is not null)
        {
            ToolTip.SetTip(_sidebarToggle, rail ? "Expand sidebar" : "Collapse sidebar");
            _sidebarToggle.HorizontalAlignment = rail ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        }
        if (_headerRow is not null && _sidebarToggle is not null)
        {
            _headerRow.Margin = rail ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 0, 10);
            if (_faceSwitch is not null) _faceSwitch.IsVisible = !rail;
            if (_railFaceSwitch is not null) _railFaceSwitch.IsVisible = rail;
            Grid.SetColumnSpan(_sidebarToggle, rail ? 3 : 1);
            Grid.SetColumn(_sidebarToggle, rail ? 0 : 2);
        }
        if (_searchButton is not null) _searchButton.IsVisible = !rail && !SpinoShown;
        if (_chatsRow is not null) _chatsRow.IsVisible = !rail;
        if (_libraryHeader is not null) _libraryHeader.IsVisible = !rail;
        ApplyLibrary();
        // In the narrow rail the two foot buttons stand one above the other.
        _navFoot.ColumnDefinitions = new ColumnDefinitions(rail ? "*" : "*,Auto");
        _navFoot.RowDefinitions = new RowDefinitions(rail ? "Auto,Auto" : "Auto");
        if (_navButtons.TryGetValue("downloads", out var downloads))
        {
            Grid.SetColumn(downloads, rail ? 0 : 1);
            Grid.SetRow(downloads, rail ? 1 : 0);
        }
    }

    /// <summary>What agents work with, under one heading in the sidebar.</summary>
    private static readonly HashSet<string> LibraryPages = ["agents", "skills", "memory", "connections", "sessions"];
    private const string LibraryFoldedKey = "library_folded";
    private readonly StackPanel _library = new() { Spacing = 2 };
    private readonly Grid _navFoot = new() { ColumnSpacing = 4, RowSpacing = 4 };
    private Button? _libraryHeader;
    private Control? _libraryChevron, _chatsRow;
    private bool _libraryOpen = true;

    internal bool LibraryOpen => _libraryOpen;

    internal void SetLibraryOpen(bool open)
    {
        _libraryOpen = open;
        _workspace.Settings.AdditionalData ??= new();
        _workspace.Settings.AdditionalData[LibraryFoldedKey] = System.Text.Json.JsonSerializer.SerializeToElement(!open);
        _workspace.SaveSettings();
        ApplyLibrary();
    }

    /// <summary>Folded, the library still shows the page the person is on, so the sidebar always says where they are.</summary>
    private void ApplyLibrary()
    {
        foreach (var id in LibraryPages)
            if (_navButtons.TryGetValue(id, out var button)) button.IsVisible = _sidebarCollapsed || _libraryOpen || button.Classes.Contains("active");
        if (_libraryChevron is not null) _libraryChevron.RenderTransform = new RotateTransform(_libraryOpen ? 0 : -90);
    }

    private readonly Panel _navSlot = new() { Width = SidebarWidth };
    private ConversationList? _sidebarList;
    private readonly Border _sidePanel = new();
    private readonly WorkspacePanel _panel;
    private readonly GridSplitter _splitter = new() { Width = 5, ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
    private readonly Button _panelToggle;
    // Collapsed workspace: a slim rail with one button per surface that has something in it.
    private readonly Border _rail = new() { Width = 48 };
    private readonly StackPanel _railItems = new() { Spacing = 4, Margin = new Thickness(4, 10) };
    private bool _overlay;
    private Window? _panelWindow;
    private readonly Dictionary<string, AppPage> _pages = new();
    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly TextBlock _downloadIndicatorLabel = Kit.Text("", "caption");
    private Border? _downloadIndicator;
    private Border? _downloadGlow;
    private int _downloadRefreshQueued;
    private (int Active, int Failed)? _downloadNavigationState;
    private readonly Button _projectButton = new();
    private TextBlock? _projectName;
    private Button? _commandButton;
    private Button? _commandIcon;
    private StackPanel? _topBarActions;
    private Grid? _topBar;
    private readonly CommandPalette _palette;
    private WindowNotificationManager? _toasts;
    private AppPage? _current;

    public DialogHost Dialogs { get; } = new();
    public Control Palette => _palette;
    public Workspace Workspace => _workspace;

    public MainWindow(Workspace workspace)
    {
        _workspace = workspace;
        workspace.Ui = this;
        Opened += async (_, _) =>
        {
            try { await OfferLegacyMigrationAsync(); }
            catch (Exception ex) { Program.StartupLog("legacy_migration_failed", ex.Message); }
        };
        workspace.Core.InstallPromptHandler = (model, _) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => InstallApprovalAsync(model));
        Title = TrexInfo.DisplayName;
        Width = 1280; Height = 820; MinWidth = 720; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://T-Rex/Assets/trex-256.png")));
        _panel = new WorkspacePanel(this);
        _controlBridge = Pages.TrexControlHost.Start(this);
        _panel.CollapseRequested += () => SetPanelOpen(false);
        _panel.ExpandRequested += () => { _workspace.Settings.WorkspacePanelWide = !_workspace.Settings.WorkspacePanelWide; _workspace.SaveSettings(); _shell.ColumnDefinitions[3].Width = new GridLength(0); UpdateLayoutForWidth(); };
        _panel.IndicatorsChanged += BuildRail;
        _panel.PopOutRequested += PopOutPanel;
        _panelToggle = Kit.IconButton(Icons.SidePanel, "Show or hide the workspace panel", () => SetPanelOpen(!PanelOpen), Kit.ShortcutText("J"));
        _palette = new CommandPalette(this);

        foreach (var page in new AppPage[] { new HomePage(this), new SpinoPage(this), new RoomPage(this), new ProjectsPage(this), new MemoryPage(this), new TeamsPage(this), new ConnectionsPage(this), new AgentsPage(this), new SkillsPage(this), new SessionsPage(this), new SettingsPage(this), new DownloadsPage(this) })
            _pages[page.Id] = page;

        BuildShell();
        _ = Task.Run(() => { try { workspace.Core.Integrations.WarmUp(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { } });
        workspace.Core.Downloads.Changed += QueueDownloadNavigationRefresh;
        workspace.Core.Integrations.Jobs.Changed += QueueDownloadNavigationRefresh;
        workspace.Core.Integrations.Jobs.Changed += QueueInstallToasts;
        Closing += (_, e) =>
        {
            // Closing the window stops a running request, so it is asked about once, like a restart for an update.
            if (!ShouldAskBeforeClosing(workspace.IsRunning || SideThreadRunning, _closeConfirmed)) return;
            e.Cancel = true;
            _ = ConfirmCloseWhileRunningAsync();
        };
        Closed += (_, _) => { ShutdownSideThreads(); workspace.Core.ControlBridge = null; _ = _controlBridge.DisposeAsync().AsTask(); workspace.Core.Downloads.Changed -= QueueDownloadNavigationRefresh; workspace.Core.Integrations.Jobs.Changed -= QueueDownloadNavigationRefresh; workspace.Core.Integrations.Jobs.Changed -= QueueInstallToasts; };
        RefreshDownloadNavigation();
        _root.Children.Add(_shell);
        _root.Children.Add(_palette);
        _root.Children.Add(Dialogs);
        Content = BuildChromeHost(_root);
        MiddleAutoScroll.Attach(this);

        if (!workspace.Settings.FirstRunComplete) ShowOnboarding();
        else Navigate(workspace.State.LastPage is { Length: > 0 } last && _pages.ContainsKey(last) ? last : "home");

        AddShortcuts();
        if (OperatingSystem.IsMacOS()) NativeMenu.SetMenu(this, BuildMacMenu());
        workspace.ProjectChanged += UpdateProjectButton;
        workspace.SessionChanged += UpdateTitle;
        workspace.SessionChanged += KeepSideThreadWithChat;
        // The first time an agent makes a plan in a chat, the side panel opens on the graph so the person sees the work take shape. Once per chat.
        workspace.Tasks.CollectionChanged += (_, _) => ShowGraphForNewPlan();
        workspace.ProjectChanged += () => CloseSideThread(dismiss: false);
        // A thread opens only when the person clicks its dot or the agent starts one; showing the browser never opens or creates one.
        UpdateProjectButton();
        SizeChanged += (_, _) => UpdateLayoutForWidth();
        Opened += OnOpened;
        Ui.WindowTitleBarTheme.Attach(this);
        HideCaptionFullScreenButton();
        Activated += (_, _) =>
        {
            StopFlash();
            // Part of the swallow instrument: a press that arrives while this is false came in unfocused, and one that never arrives at all is the
            // environment, not the app. Without both lines the two look identical afterwards.
            _workspace.Core.Log.Write("window_activated", new { at = DateTimeOffset.Now });
            _ = _workspace.RefreshConnectionAuthAsync();
        };
        // The tunnel sees the press before anything inside the window can mark it handled, so a press that reaches the window is on the record even
        // when no control answers it. The target and the button under the pointer say whether the fault is between the window and the card.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_overlayWatch is null) WatchLightDismissOverlay("first-press");
            var source = e.Source as Control;
            var button = source as Button ?? source?.GetVisualAncestors().OfType<Button>().FirstOrDefault();
            var target = source?.GetType().Name ?? e.Source?.GetType().Name ?? "none";
            _workspace.Core.Log.Write("window_press", new
            {
                target,
                button = button is null ? "" : AutomationProperties.GetName(button),
                active = IsActive,
                // A press on the light-dismiss overlay is the tester's swallowed click. The overlay itself and the chain that owns it say who took the
                // press; the children say what, if anything, it was carrying.
                overlay = target != "LightDismissOverlayLayer" || source is null ? "" : string.Join(",", new[]
                {
                    "visible=" + source.IsVisible, "hit=" + source.IsHitTestVisible, "opacity=" + source.Opacity.ToString("0.##"),
                    "children=" + source.GetVisualChildren().Count(), "chain=" + Chain(source),
                }),
            });
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// Windows 10 cannot color the system caption (DWM caption color needs Windows 11), so the bar stayed black in the blue themes.
    /// The client area now extends under the caption: the system buttons stay native, and a strip painted with the live "AppBg"
    /// theme color fills the space behind them. Other platforms keep their normal window frame.
    /// </summary>
    private Control BuildChromeHost(Control body)
    {
        if (!OperatingSystem.IsWindows()) return body;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = -1;
        // Always a full-width title row (at least 32 px) above the sidebar, page and right-edge rail, so the caption buttons sit
        // flush in the top-right corner and no side strip can reach up into that row.
        var strip = new Border { Height = 32, IsHitTestVisible = true, ZIndex = 100 };
        strip.Res(Border.BackgroundProperty, "AppBgBrush");
        // The strip owns the pointer over the whole title row, so it must start the window move itself: dragging moves the window and a
        // double click toggles maximize, as a native caption does.
        strip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(strip).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else BeginMoveDrag(e);
        };
        void Fit() => strip.Height = Math.Max(32, WindowDecorationMargin.Top);
        PropertyChanged += (_, e) => { if (e.Property == WindowDecorationMarginProperty) Fit(); };
        Fit();
        var host = new DockPanel();
        DockPanel.SetDock(strip, Dock.Top);
        host.Children.Add(strip);
        host.Children.Add(body);
        return host;
    }

    /// <summary>
    /// Avalonia draws its own caption buttons when the client area extends under the title bar, and adds a diagonal full-screen button
    /// (PART_FullScreenButton) beside minimize, maximize and close. T-Rex keeps only the three standard buttons, so that button is hidden
    /// whenever it appears, and stays hidden even if Avalonia tries to show it again.
    /// </summary>
    private void HideCaptionFullScreenButton()
    {
        if (!OperatingSystem.IsWindows()) return;
        var hooked = new HashSet<Control>();
        void Apply()
        {
            foreach (var control in this.GetVisualDescendants().OfType<Control>().Where(item => item.Name is "PART_FullScreenButton" or "PART_PopoverFullScreenButton"))
            {
                // Hidden and zero-sized, and its grid column (if any) collapsed: a hidden button that keeps its slot pushed
                // minimize, maximize and close away from the top-right corner.
                control.IsVisible = false;
                control.Width = 0; control.MinWidth = 0; control.MaxWidth = 0; control.Margin = default;
                if (control.Parent is Grid grid && Grid.GetColumn(control) is var column && column < grid.ColumnDefinitions.Count)
                    grid.ColumnDefinitions[column].Width = new GridLength(0);
                if (hooked.Add(control)) control.PropertyChanged += (_, args) => { if (args.Property == IsVisibleProperty && control.IsVisible) control.IsVisible = false; };
            }
        }
        Opened += (_, _) => Apply();
        LayoutUpdated += (_, _) => { if (hooked.Count == 0) Apply(); };
        PropertyChanged += (_, args) => { if (args.Property == WindowStateProperty || args.Property == WindowDecorationMarginProperty) Dispatcher.UIThread.Post(Apply, DispatcherPriority.Loaded); };
    }

    private Control? _overlayWatch;
    private DispatcherTimer? _overlayWatchTimer;

    /// <summary>The type chain from a control up to this window, so a log line names who owns what took the press.</summary>
    private string Chain(Control control)
    {
        var parts = new List<string>();
        for (Visual? step = control; step is not null && parts.Count < 12; step = step.GetVisualParent())
        {
            parts.Add(step is Control named && !string.IsNullOrEmpty(AutomationProperties.GetName(named))
                ? $"{step.GetType().Name}({AutomationProperties.GetName(named)})"
                : step.GetType().Name);
            if (ReferenceEquals(step, this)) break;
        }
        return string.Join(">", parts);
    }

    /// <summary>
    /// The tester's swallowed click lands on the window's light-dismiss overlay, which is hit-testable only in the first moments of a process. This
    /// records the overlay's own state, who owns it, and every change to its visibility or hit-testability from the moment the window opens, so the
    /// next cycle shows when it becomes and stops being able to take a press instead of leaving that to inference.
    /// </summary>
    private void WatchLightDismissOverlay(string when, bool logAbsent = true)
    {
        var overlay = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.GetType().Name == "LightDismissOverlayLayer");
        if (overlay is null)
        {
            if (logAbsent) _workspace.Core.Log.Write("overlay_state", new { when, present = false });
            return;
        }
        if (ReferenceEquals(overlay, _overlayWatch)) return;
        _overlayWatch = overlay;
        WriteOverlayState(when, overlay);
        overlay.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty || change.Property == InputElement.IsHitTestVisibleProperty
                || change.Property == Visual.OpacityProperty) WriteOverlayState("changed", overlay);
        };
    }

    /// <summary>
    /// The gap the first log left: the layer was absent at open and present at the press, and nothing recorded the moment it arrived, so the popup
    /// could only be bracketed between two other events. This watches for it while it is absent, writes one line the moment it appears, and stops.
    /// </summary>
    private void WatchForOverlayAppearance()
    {
        if (_overlayWatchTimer is not null || _overlayWatch is not null) return;
        var started = DateTimeOffset.Now;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _overlayWatchTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (_overlayWatch is not null || DateTimeOffset.Now - started > TimeSpan.FromMinutes(3))
            {
                timer.Stop();
                _overlayWatchTimer = null;
                return;
            }
            WatchLightDismissOverlay("appeared", logAbsent: false);
        };
        timer.Start();
    }

    private void WriteOverlayState(string when, Control overlay) => _workspace.Core.Log.Write("overlay_state", new
    {
        when,
        present = true,
        visible = overlay.IsVisible,
        hitTestable = overlay.IsHitTestVisible,
        opacity = overlay.Opacity.ToString("0.##"),
        children = overlay.GetVisualChildren().Count(),
        chain = Chain(overlay),
        // The layer itself has no children when this happens, so the popup that owns it lives beside it. Naming the
        // siblings and their children is what turns "a popup opened" into "this popup opened": a tooltip presenter, a
        // combo box dropdown and a flyout are all distinguishable by the type names here.
        beside = string.Join(",", (overlay.GetVisualParent()?.GetVisualChildren() ?? []).Select(child =>
            child.GetType().Name + "(" + string.Join("/", child.GetVisualChildren().Select(grand => grand.GetType().Name)) + ")")),
        // If the card takes focus when it is inserted and something opens a tooltip on focus, this names it without a further experiment.
        focus = FocusManager?.GetFocusedElement() is Control focused
            ? focused.GetType().Name + ":" + (AutomationProperties.GetName(focused) ?? "") : "none",
    });

    private async void OnOpened(object? sender, EventArgs e)
    {
        _toasts = new WindowNotificationManager(this) { Position = NotificationPosition.BottomRight, MaxItems = 3 };
        Program.StartupLog("window_opened", $"Visible={IsVisible}; state={WindowState}", _workspace.Core.Platform.Paths);
        Dispatcher.UIThread.Post(() =>
        {
            if (_workspace.Settings.FirstRunComplete && _current is HomePage home && !Dialogs.IsOpen)
                home.FocusComposer();
        }, DispatcherPriority.Input);
        WatchLightDismissOverlay("opened");
        WatchForOverlayAppearance();
        DispatcherTimer.RunOnce(() => WatchLightDismissOverlay("after-open"), TimeSpan.FromMilliseconds(400));
        DispatcherTimer.RunOnce(() => WatchLightDismissOverlay("settled"), TimeSpan.FromMilliseconds(1600));
        _workspace.Core.CheckBackupModels();
        foreach (var notice in _workspace.Core.StartupNotices) Toast(TrexInfo.DisplayName, notice, ToastKind.Info);
        _ = ReportUpdateOutcomeAsync();
        // Staged discovery: the window is already usable; results arrive in the background.
        await _workspace.ScanAsync();
        await CheckForUpdatesQuietlyAsync();
        StartUpdateTimer();
    }

    /// <summary>
    /// Tells a running installer that this version opened (its health check), then shows how the last update ended: "Updated to X", or
    /// which step failed, what to do and where the log is. Leftover folders from earlier updates are removed once no installer is running.
    /// </summary>
    private async Task ReportUpdateOutcomeAsync()
    {
        var core = _workspace.Core;
        var paths = core.Platform.Paths;
        UpdateHandoff.WriteReady(paths, Environment.ProcessId, TrexInfo.Version, core.Log);
        try
        {
            var outcome = await UpdateHandoff.WaitForOutcomeAsync(paths, TrexInfo.Version, TimeSpan.FromMinutes(4), core.Log, CancellationToken.None);
            if (outcome is not null)
            {
                var (title, text) = UpdateHandoff.Describe(outcome, TrexInfo.Version, ReleaseRuntimes.ManualDownloadPage(outcome.Version.Length > 0 ? "v" + outcome.Version : ""));
                if (outcome.Ok) Toast(title, text, ToastKind.Success);
                else await Dialogs.MessageAsync(title, text);
                // Removed only now: a result that is still on disk is one the user has not been told about yet.
                UpdateHandoff.Acknowledge(paths);
            }
            if (!UpdateHandoff.IsRunPending(paths)) UpdateHandoff.CleanLeftovers(UpdateService.InstallFolder(core.Platform.Os, AppContext.BaseDirectory), core.Log);
            await Task.Run(() => UpdateHandoff.CleanDownloads(paths, TrexInfo.Version, core.Log));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { core.Log.Error("update_outcome_failed", ex); }
    }

    private Button? _updateButton;
    private string _updateNotified = "";
    private Avalonia.Threading.DispatcherTimer? _updateTimer;

    /// <summary>
    /// A new release stays visible: a button above Settings until it is installed, and one toast per version. Checks repeat while T-Rex stays
    /// open, so a person who never restarts still hears about it.
    /// </summary>
    private void ShowUpdateAvailable(string version)
    {
        if (_updateButton is null)
        {
            _updateButton = Kit.Button("Update available", () => { Navigate("settings"); Page<SettingsPage>("settings").ShowSection("updates"); }, "primary", Icons.Download);
            _updateButton.IsVisible = false;
            _updateButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            _navBottom.Children.Insert(0, _updateButton);
        }
        _updateButton.IsVisible = version.Length > 0;
        if (version.Length == 0) return;
        _updateButton.Content = $"Update available · {version}";
        if (_updateNotified == version) return;
        _updateNotified = version;
        Toast($"{TrexInfo.DisplayName} {version} is available", "Open Settings > Updates to install it.", ToastKind.Info);
    }

    private void StartUpdateTimer()
    {
        if (_updateTimer is not null) return;
        _updateTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesQuietlyAsync();
        _updateTimer.Start();
    }

    /// <summary>At most once a day, and only when the user allows it. Offline is not an error, and a check that failed is tried again next start.</summary>
    private async Task CheckForUpdatesQuietlyAsync()
    {
        var state = _workspace.State;
        if (!_workspace.Core.Updates.ReleaseUpdatesEnabled
            || !UpdateCheckSchedule.IsDue(state.LastUpdateCheck, DateTimeOffset.UtcNow, _workspace.Settings.CheckForUpdates)) return;
        var completed = false;
        try
        {
            var info = await _workspace.Core.Updates.CheckAsync(CancellationToken.None);
            completed = true;
            ShowUpdateAvailable(info.Available ? info.LatestVersion : "");
        }
        catch (Exception ex) { _workspace.Core.Log.Error("update_check_failed", ex); }
        // Recorded only when the check reached the server: a failure here must not keep T-Rex from checking for the next day.
        var recorded = UpdateCheckSchedule.AfterAttempt(state.LastUpdateCheck, completed, DateTimeOffset.UtcNow);
        if (recorded != state.LastUpdateCheck) { state.LastUpdateCheck = recorded; _workspace.SaveState(); }
    }

    // ---------------------------------------------------------------- shell

    /// <summary>
    /// "New request" starts a new chat in front. It used to empty the box and leave the previous chat open, so the screen kept drawing the
    /// previous chat and its Execution card above a request the person had not sent yet. The command, the menu item and the shortcut all
    /// come here.
    /// </summary>
    internal void NewRequest()
    {
        Navigate("home");
        // A new chat starts with no project. It used to inherit the folder of the chat it followed, so an empty chat was bound to a project
        // nobody picked and its header read "Working in trex-demo" instead of offering a choice.
        if (_workspace.Project is not null) _workspace.ClearProject();
        Page<HomePage>("home").NewConversation();
    }

    private void BuildShell()
    {
        _shell.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto");
        // Header row: the two sides of T-Rex, and the collapse toggle. Collapsed, only the toggle and the marks stay.
        _searchButton = Kit.IconButton(Icons.Search, "Search chats", () => _sidebarList?.ToggleSearch());
        _sidebarToggle = Kit.IconButton(Icons.SidebarLeft, "Collapse sidebar", () => SetSidebarCollapsed(!_sidebarCollapsed));
        Avalonia.Automation.AutomationProperties.SetName(_sidebarToggle, "Collapse or expand the sidebar");
        // The two sides of T-Rex, switched at the top of the sidebar the way Claude switches Chat and Code: Spino (voice and the
        // whole computer) on the left, T-Rex (agents and code) on the right.
        _faceSwitch = BuildFaceSwitch(vertical: false);
        _railFaceSwitch = BuildFaceSwitch(vertical: true);
        _headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4, Margin = new Thickness(0, 0, 0, 10) };
        _headerRow.Children.Add(_faceSwitch);
        Grid.SetColumn(_sidebarToggle, 2); _headerRow.Children.Add(_sidebarToggle);
        _navTop.Children.Add(_headerRow);
        _navTop.Children.Add(_railFaceSwitch);
        foreach (var page in PrimaryNavigation.Select(id => _pages[id]))
        {
            var id = page.Id;
            var index = _navButtons.Count + 1;
            var label = new TextBlock { Text = page.Title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
            _navLabels.Add(label);
            var icon = Kit.Icon(page.Icon, 18);
            var row = Kit.Row(12, icon, label);
            if (id == "downloads")
            {
                _downloadGlow = new Border { CornerRadius = new CornerRadius(7) };
                _downloadIndicatorLabel.HorizontalAlignment = HorizontalAlignment.Center;
                _downloadIndicatorLabel.VerticalAlignment = VerticalAlignment.Center;
                _downloadIndicator = new Border { Child = new Grid { Children = { _downloadGlow, _downloadIndicatorLabel } },
                    Opacity = 0, Width = 18, Height = 18, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(_downloadIndicator);
            }
            var button = new Button { Content = row };
            button.Classes.Add("nav");
            _navItemButtons.Add(button);
            button.Click += (_, _) => Navigate(id);
            ToolTip.SetTip(button, NavDigitLabel(id) is { } navDigit ? $"{page.Title}  ({navDigit})" : page.Title);
            AutomationProperties.SetName(button, page.Title);
            _navButtons[id] = button;
            // Settings is pinned to the foot of the sidebar; everything else is the top navigation.
            // "+ New chat" sits on the Home row, right of Home, as its own quiet button.
            if (id == "home")
            {
                // A compact square "+" (32 x 32) on the right; Home takes all the remaining width.
                var newChat = Kit.IconButton(Icons.Plus, "New chat", () => _sidebarList?.NewChat());
                newChat.Width = 32; newChat.Height = 32; newChat.MinWidth = 32; newChat.MinHeight = 32;
                newChat.Padding = new Thickness(0);
                newChat.HorizontalAlignment = HorizontalAlignment.Right;
                newChat.VerticalAlignment = VerticalAlignment.Center;
                _homeNewChat = newChat;
                var homeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
                homeRow.Children.Add(button);
                Grid.SetColumn(newChat, 1);
                homeRow.Children.Add(newChat);
                _nav.Children.Add(homeRow);
                continue;
            }
            // The things agents work with sit together under one heading that folds; Downloads is an icon beside Settings at the foot.
            if (id is "settings") { _navFoot.Children.Add(button); continue; }
            if (id is "downloads") { Grid.SetColumn(button, 1); _navFoot.Children.Add(button); label.IsVisible = false; _navLabels.Remove(label); continue; }
            if (LibraryPages.Contains(id)) { _library.Children.Add(button); continue; }
            _nav.Children.Add(button);
        }
        _navBottom.Children.Add(_navFoot);
        var fold = Kit.Icon(Icons.ChevronDown, 12, "Text3Brush");
        _libraryChevron = fold;
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        heading.Children.Add(Kit.Text("Library", "caption", "Text3Brush"));
        Grid.SetColumn(fold, 1); heading.Children.Add(fold);
        _libraryHeader = new Button { Content = heading, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 4), Margin = new Thickness(0, 6, 0, 0), MinHeight = 24 };
        _libraryHeader.Classes.Add("subtle");
        AutomationProperties.SetName(_libraryHeader, "Show or hide the library");
        ToolTip.SetTip(_libraryHeader, "Agents, skills, tools, memory and saved work");
        _libraryHeader.Click += (_, _) => SetLibraryOpen(!_libraryOpen);
        _libraryOpen = !(_workspace.Settings.AdditionalData?.TryGetValue(LibraryFoldedKey, out var folded) == true && folded.ValueKind == System.Text.Json.JsonValueKind.True);
        _nav.Children.Add(_libraryHeader);
        _nav.Children.Add(_library);
        // The chats have a heading of their own, with their search on it.
        var chatsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(9, 8, 0, 0) };
        var chatsTitle = Kit.Text("Recent", "caption", "Text3Brush");
        chatsTitle.VerticalAlignment = VerticalAlignment.Center;
        chatsRow.Children.Add(chatsTitle);
        _searchButton.Classes.Add("inline");
        Grid.SetColumn(_searchButton, 1); chatsRow.Children.Add(_searchButton);
        _chatsRow = chatsRow;
        _nav.Children.Add(chatsRow);
        // One always-open sidebar: navigation on top, the project and chat tree in the middle (it scrolls), Settings pinned below.
        _sidebarList = new ConversationList(this);
        DockPanel.SetDock(_navBottom, Dock.Bottom);
        DockPanel.SetDock(_nav, Dock.Top);
        _navBottom.Margin = new Thickness(0, 8, 0, 0);
        _sidebarList.Margin = new Thickness(0, 2, 0, 0);
        _navDefault = new DockPanel { Children = { _navBottom, _nav, _sidebarList } };
        DockPanel.SetDock(_navTop, Dock.Top);
        _navFrame.Children.Add(_navTop);
        _navFrame.Children.Add(_navBody);
        _navBody.Content = _navDefault;
        _navHost.Child = _navFrame;
        _navHost.Padding = new Thickness(10, 12);
        _navHost.Width = SidebarWidth;
        _navHost.HorizontalAlignment = HorizontalAlignment.Left;
        _navHost.BorderThickness = new Thickness(0, 0, 1, 0);
        _navHost.Res(Border.BorderBrushProperty, "BorderBrush");
        _navHost.Res(Border.BackgroundProperty, "SurfaceBrush");
        _navSlot.Children.Add(_navHost);
        _shell.Children.Add(_navSlot);
        _sidebarCollapsed = ReadSidebarCollapsed();
        ApplySidebar();

        var main = new DockPanel();
        var top = BuildTopBar();
        DockPanel.SetDock(top, Dock.Top);
        main.Children.Add(top);
        main.Children.Add(_content);
        Grid.SetColumn(main, 1);
        _shell.Children.Add(main);

        RestorePanel();
        _sidePanel.BorderThickness = new Thickness(1, 0, 0, 0);
        _sidePanel.Res(Border.BorderBrushProperty, "BorderBrush");
        _sidePanel.Res(Border.BackgroundProperty, "SurfaceBrush");
        _shell.ColumnDefinitions[3].Width = new GridLength(Math.Clamp(_workspace.Settings.WorkspacePanelWidth, PanelMinWidth, PanelMaxWidth));
        _shell.ColumnDefinitions[3].MinWidth = 0;
        _shell.ColumnDefinitions[3].MaxWidth = PanelMaxWidth;
        Grid.SetColumn(_splitter, 2);
        _splitter.DragCompleted += (_, _) =>
        {
            if (_threadSlot is not null) return;
            _workspace.Settings.WorkspacePanelWidth = Math.Round(Math.Clamp(_shell.ColumnDefinitions[3].ActualWidth, PanelMinWidth, PanelMaxWidth));
            _workspace.SaveSettings();
        };
        Avalonia.Automation.AutomationProperties.SetName(_splitter, "Resize the workspace panel");
        _shell.Children.Add(_splitter);
        Grid.SetColumn(_sidePanel, 3);
        _shell.Children.Add(_sidePanel);

        _rail.Child = _railItems;
        _rail.BorderThickness = new Thickness(1, 0, 0, 0);
        _rail.Res(Border.BorderBrushProperty, "BorderBrush");
        _rail.Res(Border.BackgroundProperty, "SurfaceBrush");
        Grid.SetColumn(_rail, 4);
        _shell.Children.Add(_rail);
        BuildRail();
    }

    private readonly HashSet<string> _announcedInstalls = new(StringComparer.Ordinal);

    /// <summary>A short message when a tool installation ends, whichever page is open.</summary>
    private void QueueInstallToasts() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var job in _workspace.Core.Integrations.Jobs.All().Where(job => !job.Active))
        {
            if (!_announcedInstalls.Add(job.Id + "@" + job.FinishedAt?.Ticks)) continue;
            switch (job.State)
            {
                // The install succeeded; whether the tool is ready is the Tools row's fact, measured there. The toast does not guess it.
                case Trex.Core.Integrations.InstallJobState.Succeeded: Toast(job.Name + " installed", "Check Tools for its status.", ToastKind.Success); break;
                case Trex.Core.Integrations.InstallJobState.Failed: Toast(job.Name + " could not be installed", job.Message + " Open Downloads for the output.", ToastKind.Error); break;
                default: Toast(job.Name + " installation cancelled", "Nothing else was changed.", ToastKind.Info); break;
            }
        }
    }, DispatcherPriority.Background);

    private void QueueDownloadNavigationRefresh()
    {
        if (Interlocked.Exchange(ref _downloadRefreshQueued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _downloadRefreshQueued, 0);
            RefreshDownloadNavigation();
        }, DispatcherPriority.Background);
    }

    private void RefreshDownloadNavigation()
    {
        if (_downloadIndicator is not { } indicator || !_navButtons.TryGetValue("downloads", out var button)) return;
        var operations = _workspace.Core.Downloads.GetAll().GroupBy(item => (Grouped: item.Group is not null, Id: item.Group?.Id ?? item.Id)).ToArray();
        var active = operations.Count(group => group.Any(item => DownloadManager.IsActive(item.State))) + _workspace.Core.Integrations.Jobs.ActiveCount;
        var failed = operations.Count(group => group.Any(item => item.State == DownloadState.Failed)) + _workspace.Core.Integrations.Jobs.FailedCount;
        if (_downloadNavigationState == (active, failed)) return;
        _downloadNavigationState = (active, failed);
        indicator.Opacity = active + failed > 0 ? 1 : 0;
        _downloadIndicatorLabel.Text = active > 0 ? active.ToString() : "!";
        if (_downloadGlow is { } glow)
        {
            glow.Res(Border.BackgroundProperty, failed > 0 ? "WarningSoftBrush" : "AccentSoftBrush");
            glow.Classes.Set("download-glow", active > 0 && ActualThemeVariant != App.HighContrast && TextShimmer.MotionEnabled);
        }
        _downloadIndicatorLabel.Res(TextBlock.ForegroundProperty, failed > 0 ? "WarningBrush" : "TextBrush");
        var name = "Downloads";
        if (active > 0) name += $", {active} active operation{(active == 1 ? "" : "s")}";
        if (failed > 0) name += $", {failed} need attention";
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, NavDigitLabel("downloads") is { } downloadsDigit ? $"{name}  ({downloadsDigit})" : name);
    }

    /// <summary>The collapsed workspace: open it, or go straight to a surface ("Changes 3", "Browser 1").</summary>
    private void BuildRail()
    {
        _railItems.Children.Clear();
        _railItems.Children.Add(RailButton(Icons.SidePanel, "", "Open the workspace", () => SetPanelOpen(true)));
        _railItems.Children.Add(RailButton(Icons.Pulse, "", "Activity", () => ShowSurface(WorkspaceSurface.Activity)));
        foreach (var item in _panel.Indicators())
        {
            var captured = item.Surface;
            _railItems.Children.Add(RailButton(item.Icon, item.Count > 0 ? item.Count.ToString() : "", item.Count > 0 ? $"{item.Label}: {item.Count}" : item.Label, () => ShowSurface(captured)));
        }
    }

    private static Button RailButton(string icon, string count, string name, Action click)
    {
        var content = Kit.Column(0, Kit.Icon(icon, 18), count.Length > 0 ? Kit.Text(count, "caption").WithAlignment(TextAlignment.Center) : null);
        content.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Button { Content = content };
        button.Classes.Add("rail");
        button.Click += (_, _) => click();
        ToolTip.SetTip(button, name);
        ToolTip.SetPlacement(button, PlacementMode.Left);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>Opens the workspace on one surface.</summary>
    public void ShowSurface(WorkspaceSurface surface)
    {
        ShowPanel();
        _panel.Select(surface);
    }

    public void ShowActivity() => ShowSurface(WorkspaceSurface.Activity);

    private Control BuildTopBar()
    {
        _projectButton.Classes.Add("subtle");
        _projectButton.Click += (_, _) => ShowProjectMenu();
        AutomationProperties.SetName(_projectButton, "Current project");
        ToolTip.SetTip(_projectButton, "Projects and recent folders");
        // At a narrow width two text buttons side by side at the top of the window read as one control, so the search keeps only its icon
        // there and says its name in a tooltip. Both forms open the same palette.
        _commandButton = Kit.Button("Search and commands", () => _palette.Open(), "subtle", Icons.Search, shortcut: Kit.ShortcutText("K"));
        _commandIcon = Kit.IconButton(Icons.Search, "Search and commands", () => _palette.Open(), Kit.ShortcutText("K"));
        _commandIcon.IsVisible = false;
        _topSearch = _commandButton;
        var theme = Kit.IconButton(Icons.Moon, "Switch light or dark theme", ToggleTheme, Kit.ShortcutText("L", shift: true));
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(20, 10, 16, 6) };
        _topBar = bar;
        // A fixed gap, so the project name never touches the actions beside it whatever it says.
        _projectButton.Margin = new Thickness(0, 0, 12, 0);
        bar.Children.Add(_projectButton);
        var right = Kit.Row(4, _commandButton, _commandIcon, _panelToggle, theme);
        _topBarActions = right;
        Grid.SetColumn(right, 1);
        bar.Children.Add(right);
        return bar;
    }

    private void UpdateProjectButton()
    {
        var project = _workspace.Project;
        // One quiet line: chat works without a project; the folder matters only for work on files.
        _projectName = Kit.Text(project is null ? "No project" : Kit.ProjectName(project.Name), "small").Trimmed(320);
        _projectButton.Content = Kit.Row(6,
            Kit.Icon(Icons.Folder, 16, project is null ? "Text3Brush" : "AccentBrush"),
            _projectName,
            Kit.Icon(Icons.ChevronDown, 12, "Text3Brush"));
        UpdateTopBar();
        ToolTip.SetTip(_projectButton, project is null ? "Chat works without a project. Choose a folder when agents should work on files." : Trex.Core.Runtime.Redactor.ForReading(project.Path));
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        using var perfTiming = PerfDiagnostics.Time("main.title");
        var running = _workspace.IsRunning ? " - working" : "";
        Title = _workspace.Project is { } project ? $"{Kit.ProjectName(project.Name)} - {TrexInfo.DisplayName}{running}" : TrexInfo.DisplayName;
    }

    /// <summary>
    /// The room the project name may use, and whether the search shows its words. Below 1000 wide the two text controls left the search
    /// flush against the project name, which read as one control; the search keeps its icon there, the name is cut to the space that is
    /// left, and the fixed gap between them is never given away.
    /// </summary>
    private void UpdateTopBar()
    {
        if (_commandButton is null || _commandIcon is null) return;
        var compact = Bounds.Width is > 0 and < 1000;
        // A search button cut in half ("Search and comman") is worse than no button: with the panel docked there is no room for
        // the text form below a wide window, and Ctrl+K still opens the palette. The icon form keeps it one tap away.
        var noRoom = _panelWindow is null && PanelOpen && !_overlay && Bounds.Width < 1100;
        if (_topSearch is not null) _topSearch.IsVisible = !compact && !noRoom;
        _commandIcon.IsVisible = compact;
        if (_projectName is null || _topBarActions is null) return;
        var room = _topBar is { Bounds.Width: > 0 } bar ? bar.Bounds.Width : Bounds.Width;
        _topBarActions.Measure(Size.Infinity);
        var actions = _topBarActions.DesiredSize.Width;
        // The bar's own margins (20 left, 16 right) and the 12px gap that keeps the name off the actions.
        _projectName.MaxWidth = Math.Clamp(room - actions - 48, 60, 320);
    }

    private void UpdateLayoutForWidth()
    {
        var open = _panelWindow is null && PanelOpen;
        // The panel docks only while the page keeps a readable width beside it: the sidebar, the panel's own minimum and the
        // reading column. Narrower than that it floats over the page, because an empty panel taking the room from the work is
        // what squeezed the content column to about 150 px at 720 wide.
        var panelMin = _threadSlot is null ? PanelMinWidth : SplitMinWidth;
        _overlay = Bounds.Width > 0 && Bounds.Width < SidebarWidth + panelMin + ReadingMinWidth;
        _rail.IsVisible = !(open && !_overlay) && (PanelBelongsHere || SpinoShown);
        _sidePanel.IsVisible = open;
        _splitter.IsVisible = open && !_overlay;
        var column = _shell.ColumnDefinitions[3];
        UpdateTopBar();
        _panel.SetExpanded(_workspace.Settings.WorkspacePanelWide);
        if (!open || _overlay)
        {
            column.MinWidth = 0;
            column.Width = new GridLength(0);
            Grid.SetColumn(_sidePanel, open ? 1 : 3);
            Grid.SetColumnSpan(_sidePanel, open ? 3 : 1);
            // Over a narrow window the panel is a drawer from the right edge. It never covers the page whole: a strip of the page stays
            // visible and clickable, so there is always something to see and a way back (a panel over everything could not be closed).
            var drawer = Bounds.Width > 0 ? Math.Min(Math.Max(PanelMinWidth, _workspace.Settings.WorkspacePanelWidth), Bounds.Width * 0.82) : double.NaN;
            _sidePanel.HorizontalAlignment = open && !double.IsNaN(drawer) ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            _sidePanel.Width = open ? drawer : double.NaN;
            _sidePanel.ZIndex = open ? 20 : 0;
            _sidePanel.BoxShadow = open ? BoxShadows.Parse("-8 0 24 0 #40000000") : default;
        }
        else
        {
            Grid.SetColumn(_sidePanel, 3);
            Grid.SetColumnSpan(_sidePanel, 1);
            _sidePanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            _sidePanel.Width = double.NaN;
            _sidePanel.ZIndex = 0;
            _sidePanel.BoxShadow = default;
            // Compact by default (the saved width, at most a third of the window); wide takes about half.
            if (_threadSlot is not null)
            {
                // The browser and the thread share the panel's column, so it takes more of the window while they sit side by side.
                var split = Math.Max(SplitMinWidth, Math.Min(SplitMaxWidth, Bounds.Width * 0.62));
                if (column.Width.Value < SplitMinWidth || column.Width.Value > split) column.Width = new GridLength(split);
                column.MinWidth = SplitMinWidth;
                column.MaxWidth = Math.Max(SplitMinWidth, Math.Min(SplitMaxWidth, Bounds.Width * 0.75));
            }
            else
            {
            var limit = Math.Max(PanelMinWidth, Math.Min(PanelMaxWidth, Bounds.Width * (_workspace.Settings.WorkspacePanelWide ? 0.5 : 0.34)));
            var width = _workspace.Settings.WorkspacePanelWide ? limit : Math.Clamp(_workspace.Settings.WorkspacePanelWidth, PanelMinWidth, limit);
            if (column.Width.Value < 1 || column.Width.Value > limit || _workspace.Settings.WorkspacePanelWide) column.Width = new GridLength(width);
            column.MinWidth = PanelMinWidth;
            column.MaxWidth = Math.Max(PanelMinWidth, Math.Min(PanelMaxWidth, Bounds.Width * 0.6));
            }
        }
        // The rail and the panel's own header open and close it; the top bar stays free of it.
        _panelToggle.IsVisible = false;
    }

    private const double PanelMinWidth = 280, PanelMaxWidth = 900, ReadingMinWidth = 420;

    private readonly Trex.Core.Connections.TrexControlBridge _controlBridge;
    public Trex.Core.Connections.TrexControlBridge ControlBridge => _controlBridge;
    public WorkspacePanel WorkspacePanel => _panel;

    public WebPreview? OpenWeb(Uri uri)
    {
        ShowPanel();
        return _panel.OpenWeb(uri);
    }

    /// <summary>Opens the workspace panel on the Changes tab (from the change summary).</summary>
    public void ShowChanges()
    {
        ShowPanel();
        _panel.ShowChanges();
    }

    private bool _spinoPanelOpen, _panelAskedFor;

    /// <summary>The pages the panel works beside: the chat and the team room. Lists and settings use the whole width.</summary>
    private bool PanelBelongsHere => _current is null or HomePage or RoomPage;

    /// <summary>Whether the panel is open on the page that is showing.</summary>
    internal bool PanelOpen => SpinoShown ? _spinoPanelOpen : PanelBelongsHere ? _workspace.Settings.WorkspacePanelOpen : _panelAskedFor;

    private void ShowPanel()
    {
        if (!PanelOpen) SetPanelOpen(true);
    }

    public void SetPanelOpen(bool open)
    {
        if (_panelWindow is not null) { _panelWindow.Activate(); return; }
        // T-Rex's chats remember whether the panel is open. Beside Spino it starts closed, and on the other pages it opens only for what
        // was just asked for: none of those change what the chats remember.
        if (SpinoShown) _spinoPanelOpen = open;
        else if (PanelBelongsHere)
        {
            _workspace.Settings.WorkspacePanelOpen = open;
            _workspace.SaveSettings();
        }
        else _panelAskedFor = open;
        _shell.ColumnDefinitions[3].Width = new GridLength(0);
        UpdateLayoutForWidth();
    }

    /// <summary>Moves the panel into its own resizable window; closing that window docks it again.</summary>
    private void PopOutPanel()
    {
        if (_panelWindow is not null) { _panelWindow.Activate(); return; }
        CloseSideThread(dismiss: false);
        _sidePanel.Child = null;
        _panelWindow = new Window
        {
            Title = $"{TrexInfo.DisplayName} workspace", Width = 760, Height = 820, MinWidth = 420, MinHeight = 400, Icon = Icon,
            Content = new Border { Child = _panel }.Res(Border.BackgroundProperty, "SurfaceBrush"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        _panelWindow.Closed += (_, _) =>
        {
            if (_panelWindow?.Content is Border border) border.Child = null;
            _panelWindow = null;
            RestorePanel();
            _shell.ColumnDefinitions[3].Width = new GridLength(0);
            UpdateLayoutForWidth();
        };
        _panelWindow.Show(this);
        UpdateLayoutForWidth();
    }

    private bool _closeConfirmed;

    /// <summary>A running request is stopped by closing the window, so the reader is asked once before it happens.</summary>
    internal static bool ShouldAskBeforeClosing(bool running, bool closeConfirmed) => running && !closeConfirmed;

    private async Task ConfirmCloseWhileRunningAsync()
    {
        if (_closeConfirmed) return;
        if (!await ConfirmAsync("Close T-Rex while a request is running?",
                "Closing stops the request. Files it already changed stay changed, and the chat is kept so you can pick it up again.",
                "Close and stop", "Keep working")) return;
        _closeConfirmed = true;
        Close();
    }

    public void Navigate(string id)
    {
        if (!_pages.TryGetValue(id, out var page)) return;
        if (_current is not null && _current.Id != "settings") _previousPage = _current.Id;
        _current = page;
        _panelAskedFor = false;
        ApplySidebarContent();
        _content.Content = page.View;
        // Skills has its own entry and its own page: pointing its highlight at Tools told a person standing on Skills that
        // they were on Tools.
        if (id != "spino") _lastTrexPage = id;
        SpinoHost.VoiceScreenShown = id == "spino" && page is SpinoPage spinoPage && spinoPage.CurrentSection == "Voice chat";
        ApplyFace();
        var destination = id switch { "teams" => "agents", "room" => "home", _ => id };
        foreach (var (key, button) in _navButtons) button.Classes.Set("active", key == destination);
        ApplyLibrary();
        page.OnShown();
        _workspace.State.LastPage = id;
        UpdateLayoutForWidth();
    }

    public T Page<T>(string id) where T : AppPage => (T)_pages[id];

    public void ShowOnboarding()
    {
        var onboarding = new OnboardingView(this, () =>
        {
            _root.Children.RemoveAt(0);
            _root.Children.Insert(0, _shell);
            Navigate("home");
        });
        _root.Children.RemoveAt(0);
        _root.Children.Insert(0, onboarding);
    }

    // -------------------------------------------------------------- projects

    /// <summary>Asks for a folder and hands back its path, without opening it as a project.</summary>
    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>
    /// Where a project folder comes from. The native folder dialog cannot be driven from a test, so the picker sits behind
    /// this hook: it is null in the program and uses the real dialog, and a test hands back a path instead. That is what
    /// lets the confirmation that guards project creation be exercised end to end rather than only read.
    /// </summary>
    internal Func<string, Task<string?>>? ProjectFolderPicker { get; set; }

    /// <summary>Asks for the folder a project will be created in, through the test hook when one is set.</summary>
    internal async Task<string?> ChooseProjectFolderAsync()
    {
        if (ProjectFolderPicker is { } picker) return await picker("Choose a project folder");
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a project folder", AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task PickProjectAsync()
    {
        if (await ChooseProjectFolderAsync() is not { } path) return;
        // The folder becomes a project, and everything the agents do afterwards happens in it, so the full path is shown and
        // confirmed before the project exists. A picker that adds a character nobody typed would otherwise create it in the
        // wrong place silently.
        var known = _workspace.Core.SettingsStore.AllProjects().Any(profile =>
            string.Equals(profile.Path.TrimEnd('/', '\\'), path.TrimEnd('/', '\\'), StringComparison.Ordinal));
        if (!known && !await ConfirmAsync("Create a project in this folder?",
                Trex.Core.Runtime.Redactor.ForReading(path) + "\n\nEverything the agents do for this project happens in this folder.",
                "Create project", "Cancel")) return;
        _workspace.OpenProject(path);
    }

    private void ShowProjectMenu()
    {
        var menu = new ContextMenu();
        foreach (var path in _workspace.Settings.RecentProjects.Take(8))
        {
            var item = new MenuItem { Header = $"{Path.GetFileName(path.TrimEnd('/', '\\'))}  —  {Trex.Core.Runtime.Redactor.ForReading(path)}" };
            item.Click += (_, _) => _workspace.OpenProject(path);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        // One name for the state everywhere: the header says "No project", so the menu says it too, and it is marked when it is
        // the scope in force.
        var chat = new MenuItem { Header = "No project", ToggleType = MenuItemToggleType.Radio, IsChecked = _workspace.Project is null };
        chat.Click += (_, _) => { _workspace.ClearProject(); Navigate("home"); };
        menu.Items.Add(chat);
        var open = new MenuItem { Header = "Open project folder...", InputGesture = Kit.Gesture(Key.O) };
        open.Click += async (_, _) => await PickProjectAsync();
        menu.Items.Add(open);
        var manage = new MenuItem { Header = "Manage projects" };
        manage.Click += (_, _) => Navigate("projects");
        menu.Items.Add(manage);
        menu.Open(_projectButton);
    }

    // ----------------------------------------------------------------- theme

    public void ToggleTheme()
    {
        var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark || ActualThemeVariant.InheritVariant == Avalonia.Styling.ThemeVariant.Dark;
        _workspace.Settings.Theme = dark ? ThemeChoice.Light : ThemeChoice.Dark;
        _workspace.SaveSettings();
        App.ApplyTheme(_workspace.Settings.Theme);
    }

    // ------------------------------------------------------------- shortcuts

    // What each window shortcut does, recorded where it is bound so the help cannot drift from the bindings.
    private readonly List<(string Keys, string Action)> _shortcutHelp = [];

    /// <summary>The text for one key as the help shows it: digits and punctuation as typed, letters by name.</summary>
    internal static string KeyText(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(System.Globalization.CultureInfo.InvariantCulture),
        Key.OemComma => ",",
        Key.Oem3 => "`",
        _ => key.ToString(),
    };

    /// <summary>
    /// Every shortcut the help lists: the window bindings, the workspace panel's surface
    /// keys, and the two keys handled by the request box and dialogs themselves.
    /// </summary>
    internal IReadOnlyList<(string Keys, string Action)> ShortcutHelp() =>
    [
        .. _shortcutHelp,
        .. WorkspacePanel.QuickSurfaces.Select((surface, index) => (WorkspacePanel.QuickShortcut(index), "Open " + WorkspacePanel.SurfaceName(surface) + " in the workspace panel")),
        (Kit.ShortcutText("Enter"), "Send request (in the request box)"),
        ("Esc", "Close dialogs"),
    ];

    private void AddShortcuts()
    {
        void Bind(KeyGesture gesture, Action action, string? help = null)
        {
            if (help is not null)
                _shortcutHelp.Add((Kit.ShortcutText(KeyText(gesture.Key), gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)), help));
            BindKey(gesture, action);
        }
        void BindKey(KeyGesture gesture, Action action) => KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = new RelayCommand(() =>
        {
            if (Dialogs.IsOpen) return;
            // A focused terminal owns control keys such as Ctrl+N/F/J/K. Keep the
            // explicit command-palette escape available without stealing shell editing.
            if (FocusManager?.GetFocusedElement() is Control focused
                && focused.GetVisualAncestors().OfType<NativeTerminalPane>().Any()
                && !(gesture.Key == Key.P && gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)) && gesture.Key != Key.Oem3) return;
            action();
        }) });
        Bind(Kit.Gesture(Key.K), () => _palette.Open(), "Search and commands");
        Bind(Kit.Gesture(Key.P, shift: true), () => _palette.Open(), "Command palette");
        Bind(Kit.Gesture(Key.N), () => { Navigate("home"); Page<HomePage>("home").NewConversation(); }, "New request");
        Bind(Kit.Gesture(Key.O), () => _ = PickProjectAsync(), "Open project folder");
        Bind(Kit.Gesture(Key.F), () => { Navigate("home"); Page<HomePage>("home").FocusComposer(clear: false); }, "Search live work");
        Bind(Kit.Gesture(Key.OemComma), () => Navigate("settings"), "Settings");
        Bind(Kit.Gesture(Key.L, shift: true), ToggleTheme, "Light or dark theme");
        Bind(Kit.Gesture(Key.J), () => SetPanelOpen(!PanelOpen), "Show or hide the workspace panel");
        Bind(Kit.Gesture(Key.Oem3), () => { SetPanelOpen(true); _panel.Select(WorkspaceSurface.Terminal); }, "Open the terminal");
        foreach (var id in PrimaryNavigation)
        {
            if (NavShortcutKey(id) is not { } key) continue;
            Bind(Kit.Gesture(key), () => Navigate(id));
        }
        // Printed the way the digits are actually pressed: on their own, not as a Ctrl chord.
        var digitLabels = PrimaryNavigation.Select(NavDigitLabel).OfType<string>().ToList();
        if (digitLabels.Count > 0)
            _shortcutHelp.Add((digitLabels[0] + " ... " + digitLabels[^1], "Go to a page, in the order of the sidebar"));
    }

    public IReadOnlyList<PaletteCommand> Commands() =>
    [
        new("New request", Icons.Plus, Kit.ShortcutText("N"), NewRequest),
        new("Spino: voice and the whole computer", Icons.Talk, "", () => ShowFace(true)),
        new("T-Rex: agents and code", Icons.Code, "", () => ShowFace(false)),
        new("Open project folder...", Icons.Folder, Kit.ShortcutText("O"), () => _ = PickProjectAsync()),
        new("Read terminal output", Icons.Terminal, "", () => { SetPanelOpen(true); _panel.ReadTerminalOutput(); }),
        new("Preview a file...", Icons.File, "", () => { SetPanelOpen(true); _ = _panel.ChoosePreviewAsync(); }),
        new("Time limits", Icons.Refresh, "", () => { Navigate("settings"); Page<SettingsPage>("settings").ShowSection("recovery"); }),
        new("Go to Home", Icons.Home, Kit.ShortcutText("1"), () => Navigate("home")),
        new("Downloads and installations", Icons.Download, "", () => Navigate("downloads")),
        new("Change agents and teams", Icons.Agent, "", () => Navigate("agents")),
        new("Install a skill", Icons.Skills, "", () => Navigate("skills")),
        new("Search past activity", Icons.History, "", () => { Navigate("sessions"); Page<SessionsPage>("sessions").FocusSearch(); }),
        new("Open diagnostics", Icons.Info, "", () => { Navigate("settings"); Page<SettingsPage>("settings").ShowSection("diagnostics"); }),
        new("Toggle light or dark theme", Icons.Moon, Kit.ShortcutText("L", shift: true), ToggleTheme),
        new("Scan this computer again", Icons.Refresh, "", () => _ = _workspace.ScanAsync()),
        new("Check for updates", Icons.Download, "", () => { Navigate("settings"); Page<SettingsPage>("settings").ShowSection("updates"); }),
        new("Settings", Icons.Settings, Kit.ShortcutText(","), () => Navigate("settings")),
        // The one page that holds saved approvals had no entry here, so typing its own name found nothing: the tester searched "permissions" and got
        // an empty list while "settings" returned Settings. The page is reachable by the word a person would type for it.
        new("Permissions and saved approvals", Icons.Lock, "", () => _ = PermissionsView.ShowAsync(this)),
        new("Keyboard shortcuts", Icons.Keyboard, "", ShowShortcuts),
    ];

    private void ShowShortcuts()
    {
        var rows = ShortcutHelp();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 16 };
        for (var index = 0; index < rows.Count; index++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var keys = Kit.Text(rows[index].Keys, "mono");
            var action = Kit.Text(rows[index].Action, "body");
            Grid.SetRow(keys, index); Grid.SetRow(action, index); Grid.SetColumn(action, 1);
            grid.Children.Add(keys); grid.Children.Add(action);
        }
        _ = Dialogs.ShowAsync("Keyboard shortcuts", Kit.Column(8, Kit.Text("Shortcuts are optional; every action is also a button.", "small"), grid), ["Close"]);
    }

    private NativeMenu BuildMacMenu()
    {
        NativeMenuItem Item(string header, Action action, KeyGesture? gesture = null)
        {
            var item = new NativeMenuItem(header) { Gesture = gesture };
            item.Click += (_, _) => action();
            return item;
        }
        var file = new NativeMenu();
        file.Items.Add(Item("New request", NewRequest, Kit.Gesture(Key.N)));
        file.Items.Add(Item("Open project folder...", () => _ = PickProjectAsync(), Kit.Gesture(Key.O)));
        var view = new NativeMenu();
        foreach (var page in _pages.Values) { var id = page.Id; view.Items.Add(Item(page.Title, () => Navigate(id))); }
        view.Items.Add(new NativeMenuItemSeparator());
        view.Items.Add(Item("Toggle light or dark theme", ToggleTheme, Kit.Gesture(Key.L, shift: true)));
        var help = new NativeMenu();
        help.Items.Add(Item("Keyboard shortcuts", ShowShortcuts));
        help.Items.Add(Item("Diagnostics", () => { Navigate("settings"); Page<SettingsPage>("settings").ShowSection("diagnostics"); }));
        var menu = new NativeMenu();
        menu.Items.Add(new NativeMenuItem("File") { Menu = file });
        menu.Items.Add(new NativeMenuItem("View") { Menu = view });
        menu.Items.Add(new NativeMenuItem("Help") { Menu = help });
        return menu;
    }

    // ------------------------------------------------------ IWorkspaceUi

    public void Toast(string title, string message, ToastKind kind)
    {
        // The notification control cuts a long message off at its own width, mid-word ("Starting as a ne…"), which reads as a bug
        // rather than as a short message. The text is shortened here at a word boundary instead, and the whole sentence is logged so
        // nothing is lost.
        var shown = ToastText(message);
        if (!string.Equals(shown, message, StringComparison.Ordinal)) _workspace.Core.Log.Write("toast_shortened", new { title, message });
        _toasts?.Show(new Notification(title, shown, kind switch { ToastKind.Success => NotificationType.Success, ToastKind.Error => NotificationType.Error, _ => NotificationType.Information }, TimeSpan.FromSeconds(kind == ToastKind.Error ? 10 : 5)));
    }

    /// <summary>A toast message that fits the toast: cut at a word boundary, never mid-word, and only when it has to be.</summary>
    internal static string ToastText(string message)
    {
        const int limit = 110;
        if (message.Length <= limit) return message;
        // A path has no spaces in it, so there is no word boundary to cut at, and its tail is the part that answers "where did my file go":
        // the file name. Measured with a destination 112 characters long, cutting the tail made the toast read ".../saved/r52a.t…". A message
        // with no spaces keeps its start and its end and loses the middle instead.
        if (!message.Contains(' '))
        {
            var tail = Math.Min(limit / 2, message.Length / 2);
            var head = limit - tail - 1;
            return message[..head].TrimEnd('/', '\\') + "…" + message[^tail..];
        }
        var cut = message.LastIndexOf(' ', Math.Min(limit, message.Length - 1));
        return (cut > 40 ? message[..cut] : message[..limit]).TrimEnd(' ', ',', ';', ':') + "…";
    }

    public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false)
    {
        // A finished request is already on screen in Home or the Live work: no toast on top of it.
        var visible = IsActive && (onlyWhenInactive || _current?.Id is "home" or "room");
        if (!visible) Toast(title, message, kind);
        if (IsActive) return;
        if (!_workspace.Core.Platform.Notify(title, message)) Flash();
    }

    /// <summary>
    /// An installation made by the AGEX installer is moved only when the user says so: the installer script lives inside that folder and no
    /// signature covers it, so start-up asks instead of running it on its own. Saying yes starts the move and closes this window; the installer
    /// waits for this process and then starts T-Rex from its own folder.
    /// </summary>
    private async Task OfferLegacyMigrationAsync()
    {
        if (Program.LegacyMigrationFolder is not { } legacy) return;
        Program.LegacyMigrationFolder = null;
        var confirmed = await ConfirmAsync("Move the AGEX installation?",
            $"T-Rex was installed by the AGEX installer in {legacy}.\n\nMoving it to the T-Rex folder runs the installer script inside that folder, which T-Rex cannot verify. Move it now?",
            "Move it", "Not now");
        if (!confirmed)
        {
            Program.StartupLog("legacy_migration_declined", "The user did not confirm the move of " + legacy);
            return;
        }
        if (Program.StartLegacyMigration(legacy)) Close();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) =>
        await Dialogs.ShowAsync(title, Kit.Text(message, "body"), [confirm, cancel]) == 0;

    /// <summary>
    /// The one install dialog. The repository link is a real link the person can open before deciding; the default button is Deny.
    /// </summary>
    public async Task<Trex.Core.Installs.InstallChoice> InstallApprovalAsync(Trex.Core.Installs.InstallDialogModel model)
    {
        Control Row(string label, string value) { var text = Kit.Selectable(label + ": " + value, "body"); return text; }
        var link = Kit.Button(model.RepositoryUrl, () =>
        {
            if (Uri.TryCreate(model.RepositoryUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                try { Workspace.Core.Platform.OpenUrl(uri); } catch (Exception ex) { Toast("Could not open the link", ex.Message, ToastKind.Error); }
        }, "inline", Icons.External, "Open this link in your browser to inspect it before you decide");
        AutomationProperties.SetName(link, "Open " + model.RepositoryUrl);
        var body = Kit.Column(8,
            Kit.Text(model.What, "body"),
            Kit.Text(model.RequestedBy.Length > 0 ? "Requested by: " + model.RequestedBy : "Requested by you", "small"),
            Kit.Text("Source", "small"), link,
            Row("Pinned to", model.Pin),
            Row("Content hash (SHA-256)", model.ContentHash),
            Kit.Text("What it may run", "small"),
            Kit.Text(model.Runs.Count == 0 ? "Nothing." : string.Join("\n", model.Runs.Select(item => "- " + item)), "body"),
            Kit.Text("T-Rex checks the content against this hash again after it installs and removes it if it does not match.", "caption"));
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        // Allow, Deny, Always allow for this project. Deny is the default and the answer to Esc.
        var index = await Dialogs.ShowAsync(model.Title, body, ["Allow", "Deny", "Always allow for this project"], defaultIndex: 1, cancelIndex: 1, maxWidth: 640);
        return index switch { 0 => Trex.Core.Installs.InstallChoice.Allow, 2 => Trex.Core.Installs.InstallChoice.AlwaysAllowForProject, _ => Trex.Core.Installs.InstallChoice.Deny };
    }

    public async Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request)
    {
        var files = request.Title.Contains("change files", StringComparison.OrdinalIgnoreCase);
        var detail = Kit.Text(request.Detail, "body");
        detail.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var body = Kit.Column(10,
            detail,
            request.Agents.Count > 0 ? Kit.Text((files ? "Agents that may change files: " : "Agents: ") + string.Join(", ", request.Agents), "small") : null,
            Kit.Text("Trust this session: T-Rex stops asking for task and file-change approvals in this request, except for payments, sending messages, deleting data, publishing and changing passwords or keys.", "caption"));
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        string[] buttons = files ? ["Allow", "Trust this session", "Allow and trust this project", "Don't allow"] : ["Allow", "Trust this session", "Don't allow"];
        // Enter and Esc both answer "Don't allow": approving always takes a deliberate click on an allow button.
        var choice = await Dialogs.ShowAsync(request.Title, body, buttons, defaultIndex: buttons.Length - 1, cancelIndex: buttons.Length - 1);
        return buttons[Math.Clamp(choice, 0, buttons.Length - 1)] switch
        {
            "Allow" when choice >= 0 => ApprovalDecision.Allow,
            "Trust this session" => ApprovalDecision.AllowForSession,
            "Allow and trust this project" => ApprovalDecision.AllowAndTrust,
            _ => ApprovalDecision.Deny,
        };
    }

    public async Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all)
    {
        var detail = Kit.Text(missing.Detail, "body");
        detail.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var others = all.Where(item => item != missing).Select(item => Kit.Text("Also: " + item.Title + (item.Blocking ? "" : " (optional)"), "small")).ToArray();
        var body = Kit.Column(10, [detail, .. others, Kit.Text("T-Rex never turns anything on without you. You can change this later under Settings > Permissions.", "caption")]);
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var choice = await Dialogs.ShowAsync(missing.Title, body, [missing.FixLabel, "Continue without it", "Cancel"], defaultIndex: 0, cancelIndex: 2);
        if (choice == 0 && missing.Fix == RecoveryKind.OpenAgents) { Navigate("agents"); return MissingChoice.Cancel; }
        return choice switch { 0 => MissingChoice.Fix, 1 => MissingChoice.Continue, _ => MissingChoice.Cancel };
    }

    /// <summary>Every missing permission in one card: what the request needs, one button to allow them, one to continue without.</summary>
    public async Task<MissingBatchChoice> ResolveMissingBatchAsync(IReadOnlyList<MissingCapability> missing)
    {
        var rows = missing.Select(item => (Control)Kit.Column(2,
            Kit.Text("• " + item.Title, "body"),
            Kit.Text(item.Detail, "caption", "Text3Brush"))).ToList();
        var summary = Kit.Text(MissingSummary(missing), "body");
        var body = Kit.Column(10, [summary, .. rows,
            Kit.Text("T-Rex never turns anything on without you. You can change this later in Permissions.", "caption")]);
        foreach (var text in body.Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<TextBlock>()).Append(summary))
            text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var choice = await Dialogs.ShowAsync("Allow what this request needs?", body, ["Allow these", "Continue without them", "Cancel"], defaultIndex: 2, cancelIndex: 2);
        return choice switch { 0 => MissingBatchChoice.Allow, 1 => MissingBatchChoice.Continue, _ => MissingBatchChoice.Cancel };
    }

    /// <summary>The one line that says what the request needs, in the reader's words.</summary>
    internal static string MissingSummary(IReadOnlyList<MissingCapability> missing) =>
        "This request needs: " + string.Join(", ", missing.Select(item => item.Fix switch
        {
            RecoveryKind.AllowFileChanges => "read and change files",
            RecoveryKind.EnableCommands => "run commands",
            RecoveryKind.EnableNetwork => "network",
            RecoveryKind.EnableBrowser => "the browser",
            RecoveryKind.EnableComputerControl => "computer control",
            RecoveryKind.EnableMcp => "connected tools",
            _ => item.Title.ToLowerInvariant(),
        }).Distinct()) + ".";

    public async Task<ChecklistAnswer> ChecklistAsync(string title, string detail, IReadOnlyList<ChecklistItem> items)
    {
        var boxes = items.Select(item => (Item: item, Box: new CheckBox { IsChecked = item.Checked, Content = Kit.Column(1, Kit.Text(item.Label, "body"), Kit.Text(item.Detail, "caption", "Text3Brush")) })).ToList();
        var intro = Kit.Text(detail, "body");
        intro.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        foreach (var text in boxes.SelectMany(entry => ((StackPanel)entry.Box.Content!).Children.OfType<TextBlock>())) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var body = Kit.Column(10, [intro, .. boxes.Select(entry => (Control)entry.Box)]);
        var choice = await Dialogs.ShowAsync(title, body, ["Install selected", "Continue without", "Cancel"], defaultIndex: 0, cancelIndex: 2);
        if (choice == 2 || choice < 0) return new(true, true, []);
        return new(true, false, choice == 0 ? boxes.Where(entry => entry.Box.IsChecked == true).Select(entry => entry.Item.Id).ToList() : []);
    }

    public bool RunInPanelTerminal(string program, IReadOnlyList<string> arguments, string folder, Action? finished = null)
    {
        try
        {
            SetPanelOpen(true);
            return _panel.RunInTerminal(program, arguments, finished);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { return false; }
    }

    public Task<bool> ConnectToolAsync(string skillId) => new Pages.ConnectWizard(this).RunAsync(skillId);

    public async Task CopyAsync(string text)
    {
        if (Clipboard is null) return;
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(Avalonia.Input.DataFormat.Text, text);
        var data = new Avalonia.Input.DataTransfer();
        data.Add(item);
        await Clipboard.SetDataAsync(data);
        Toast("Copied", "Copied to the clipboard.", ToastKind.Success);
    }

    // ------------------------------------------------------ single instance

    // ------------------------------------------------ Windows taskbar flash

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Window; public uint Flags; public uint Count; public uint Timeout; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    private void Flash()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = 3 | 12, Count = 0, Timeout = 0 };
        FlashWindowEx(ref info);
    }

    private void StopFlash()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle) return;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = 0 };
        FlashWindowEx(ref info);
    }
}

public sealed class RelayCommand(Action action) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
