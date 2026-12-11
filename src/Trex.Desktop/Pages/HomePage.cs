using Trex.Core.Attachments;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Projects;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace Trex.Desktop.Pages;

/// <summary>
/// Home answers four questions at a glance: which project, which agents,
/// what is happening now, and what to type next.
/// </summary>
public sealed partial class HomePage(MainWindow window) : AppPage(window)
{
    private readonly TextBox _composer = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 220,
        PlaceholderText = "Message T-Rex...",
    };
    // Chat-first layout: the conversation fills the page; the composer sits at the bottom.
    private readonly ContentControl _welcome = new(), _interrupted = new();
    private readonly ContentControl _noAi = new();
    private readonly WrapPanel _agentRoster = new() { Margin = new Thickness(16, 4, 16, 6) };
    /// <summary>The Agents heading and its refresh control, hidden with the roster when there is no agent to show.</summary>
    private Control? _agentsHeader;
    private string _rosterSignature = "";
    private readonly ContentControl _userBubble = new();
    private readonly StackPanel _thread = new() { Spacing = 16 };
    private readonly StackPanel _tips = new();
    private readonly Button _skillsButton = new();
    private readonly Button _fullAccess = new() { Content = "Full Access is on · turn off", IsVisible = false };
    /// <summary>Shown while any agent's CLI has an access level above Standard (Settings, Agent access).</summary>
    private readonly Button _agentAccess = new() { IsVisible = false };
    private ConnectionUi? _connectionUi;
    private ConnectionUi ConnectionUi => _connectionUi ??= new ConnectionUi(Window);
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _connection = Kit.Text("", "caption");
    private readonly Avalonia.Threading.DispatcherTimer _connectionClock = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly ContentControl _question = new();
    private readonly StackPanel _approvalCards = Kit.Column(8);
    /// <summary>The notices above the run: one area, so a second and third notice read as the same thing as the first.</summary>
    private readonly StackPanel _notices = new() { Spacing = 0 };
    private Border _trustBanner = new() { IsVisible = false };
    private string _approvalCardKey = "";
    private readonly ContentControl _live = new();
    /// <summary>Before a request: what is installed and what the next request would use. Hidden while a run is live or a chat is on screen.</summary>
    private readonly RunSetupStrip _setupStrip = new() { Margin = new Thickness(Kit.Space5, 2, Kit.Space5, 6) };
    /// <summary>While a run is live: the skills the run was actually given, in the composer column above the box.</summary>
    private readonly RunSetupStrip _runStrip = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private LiveActivityHeader? _liveHeader;
    private RunStatsColumn? _stats;
    /// <summary>The curtain opens by itself once, the first time a plan exists. After that the person controls it.</summary>
    private bool _curtainOpened;
    private readonly ContentControl _steerPrompt = new();
    private readonly StackPanel _steerStream = new() { Spacing = 10 };
    private string _steerText = "", _steerKey = "";
    private LivePlanBar? _planBar;
    private readonly ContentControl _result = new();
    private readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal };
    private readonly Avalonia.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>The last stop-window answer shown, so the clock only rebuilds the actions when the answer changes.</summary>
    private bool _stopUnconfirmed;
    /// <summary>The chat the box currently holds. When the open chat changes, the box swaps to that chat's own draft and nothing else.</summary>
    private string _composerChatId = "";

    public override string Id => "home";
    public override string Title => "Home";
    public override string Icon => Icons.Home;

    protected override Control Build()
    {
        AutomationProperties.SetName(_composer, "Request");
        _composer.Classes.Add("bare");
        _composer.MinHeight = 44;
        // The box opens on the draft of the chat it belongs to, and on no other chat's.
        _composerChatId = Workspace.ComposerChatId;
        _composer.Text = Workspace.DraftFor(_composerChatId);
        _composer.TextChanged += (_, _) =>
        {
            // From the first keystroke the box belongs to the person. A draft arriving later must not touch it.
            _composerTouched = true;
            Workspace.SaveDraft(_composer.Text ?? "");
            // Editing the message withdraws a pending Steer confirmation.
            if (_steerText.Length > 0 && (_composer.Text ?? "").Trim() != _steerText) HideSteerPrompt();
            // The skills the next request would use follow the draft, so the strip before a run follows it too.
            RefreshRunSetupSoon();
        };
        Workspace.SteerTurns.CollectionChanged += (_, _) => RefreshSteerStream();
        // Like a chat app: Enter sends, Shift+Enter starts a new line.
        _composer.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (_slash.IsVisible && _slash.Current is { } slashChoice)
            {
                if (e.Key is Key.Down or Key.Up) { e.Handled = true; _slash.Move(e.Key == Key.Down ? 1 : -1); return; }
                if (e.Key is Key.Tab or Key.Enter) { e.Handled = true; _ = PickSlashAsync(slashChoice); return; }
                if (e.Key == Key.Escape) { e.Handled = true; _slash.Close(); return; }
            }
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; _ = SendAsync(); return; }
            if (e.Key == Key.V && e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) _ = PasteAttachmentsAsync();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Nothing is matched against the text while it is typed: skills and tools follow the submitted request, not substrings.
        // The text line is the first thing in the box and everything that appears inside it sits below, so a strip or a button
        // arriving can never push the line the person is typing on down under their hands.
        var composer = new Border { Child = Kit.Column(2, _steerPrompt, _slash, _chips, _composer, _connection, _voiceRow, BuildComposerFooter()) };
        BuildSlashAndContext();
        composer.Classes.Add("composer");
        // The notice strip and the pickers live inside the box, so the text line moves when they appear. A click that lands on the box
        // itself, and not on one of its controls, puts the caret back where the person meant to click.
        composer.PointerPressed += (_, e) =>
        {
            if (ShouldFocusComposer(e.Source)) _composer.Focus();
        };
        DragDrop.SetAllowDrop(composer, true);
        composer.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && !Workspace.IsRunning ? DragDropEffects.Copy : DragDropEffects.None);
        composer.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (Workspace.IsRunning) return;
            AddAttachments(e.DataTransfer.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>() ?? []);
        });
        Workspace.PendingAttachments.CollectionChanged += (_, _) => { RefreshChips(); RefreshChipsSoon(); };
        RefreshChips();

        Workspace.SessionChanged += Refresh;
        Workspace.SessionChanged += RefreshRunSetup;
        Workspace.SessionChanged += SwitchComposerToOpenChat;
        Workspace.SessionChanged += RefreshUsageStrip;
        Workspace.SessionChanged += () => PerfDiagnostics.Mark("ev.session");
        _connectionClock.Tick += (_, _) => RefreshConnectionStatus();
        composer.AttachedToVisualTree += (_, _) => _connectionClock.Start();
        composer.DetachedFromVisualTree += (_, _) => _connectionClock.Stop();
        Workspace.ProjectChanged += () => { RestoreDraft(Workspace.DraftFor(Workspace.ComposerChatId)); _fullAccess.IsVisible = Workspace.FullAccessActive && !_composerCompact; RefreshTrustBanner(); Refresh(); };
        Workspace.ScanChanged += () => { RefreshAgents(); RefreshWelcome(); RefreshRunSetupSoon(); };
        Workspace.SettingsChanged += () => { PerfDiagnostics.Mark("ev.settings"); RefreshAgents(); RefreshChipsSoon(); RefreshRunSetupSoon(); };
        _clock.Tick += (_, _) => RefreshClock();
        Workspace.RuntimeChanged += RefreshLiveSoon;
        Workspace.RuntimeChanged += RefreshRunSetupSoon;
        Workspace.RunSkillsChanged += RefreshRunSetup;
        Workspace.RuntimeChanged += () => { _fullAccess.IsVisible = Workspace.FullAccessActive && !_composerCompact; RefreshTrustBanner(); };
        Workspace.SettingsChanged += () => { _fullAccess.IsVisible = Workspace.FullAccessActive && !_composerCompact; RefreshAgentAccess(); };
        Workspace.AgentChanged += _ => { PerfDiagnostics.Mark("ev.agent"); RefreshAgentRoster(); };
        Workspace.Tasks.CollectionChanged += (_, _) => RefreshLiveSoon();
        Workspace.RequestSkillsChanged += () => { RefreshSkillChips(); RefreshTipsSoon(); RefreshRunSetupSoon(); };
        Workspace.ChatAgentsChanged += RefreshAgentRosterSoon;
        Workspace.ChatAgentsChanged += RefreshRunSetupSoon;
        Workspace.ConnectionsChanged += () => { RefreshWelcome(); RefreshTipsSoon(); RefreshRunSetupSoon(); };
        Workspace.PendingAttachments.CollectionChanged += (_, _) => RefreshTipsSoon();
        Workspace.ModeChanged += () => { SyncPickers(); RefreshPlaceholder(); RefreshChipsSoon(); };
        // The conversation is the page: one reading column, no boxes around the chat.
        var conversation = Kit.Column(22, _welcome, _interrupted, _thread, _userBubble, _live, _steerStream, _approvalCards, _question, _result);
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(Kit.Space5, Kit.Space4, Kit.Space5, Kit.Space4), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Stretch, Child = conversation },
        };
        _conversationScroll = scroll;
        _conversationFollow = new FollowScrollView(scroll, animateAppends: true) { Name = "ConversationFollow" };
        // A card that cannot fit is scrolled to its answers, which leaves its top above the fold. That is only honest if the page says so.
        scroll.ScrollChanged += (_, _) => RefreshAnswerCue();
        // The composer keeps its own row with air above it, so the transcript ends before the box rather than against it.
        var composerHost = new Border { Padding = new Thickness(Kit.Space5, Kit.Space3, Kit.Space5, Kit.Space4), MaxWidth = 820, Child = Kit.Column(6, _runStrip, _tips, composer) };
        var view = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        _planBar = new LivePlanBar(id => Workspace.Core.Registry.Get(id)?.Name ?? id);
        // Every open and close of the plan list writes one line with its reason, so a session can be read in order instead of guessed at
        // from the time of a press.
        _planBar.Log = (name, data) => Workspace.Core.Log.Write(name, data);
        // Opening the list moves the page, so a question already waiting is brought back into view in the same pass. It also settles the
        // curtain: once the person has opened the plan list themselves, the one-second clock's auto-open has nothing left to do, and it must
        // never re-open a list they just closed. That was the double toggle in the tester's session: a press closed the list and the clock
        // opened it again 127 ms later.
        _planBar.Opened = () => { _curtainOpened = true; BringAnswersIntoView(); };
        _liveHeader = new LiveActivityHeader(Workspace);
        Workspace.SessionChanged += () => _liveHeader?.Sync();
        BuildTrustBanner();
        _agentsHeader = AgentsHeader();
        view.Children.Add(Kit.Column(0, _notices, _liveHeader, _planBar, _agentsHeader, _agentRoster, _setupStrip));
        // The flow keeps the reading column; the request's totals sit in a fixed place at its right, outside the scroll.
        _stats = new RunStatsColumn(Workspace);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        body.Children.Add(_conversationFollow);
        // The transcript fades into the page where the composer begins. A hard edge through a line of text is what makes a
        // window look unfinished, and the fade keeps the page's own surface between the last words and the box at any width.
        var fade = new Border { Height = 28, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        fade.Res(Border.BackgroundProperty, "AppBgBrush");
        fade.OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.White, 1) },
        };
        body.Children.Add(fade);
        // The other edge of the same idea: a card whose answers are out of sight says so, at the edge they are past. The state a person is actually
        // stranded in is the answers below the composer, so that cue is the one that matters; the one above is for a card taller than the panel.
        _cueBelowText = Kit.Text(CueBelowText, "caption");
        _cueAboveText = Kit.Text(CueAboveText, "caption");
        _cueBelowText.HorizontalAlignment = HorizontalAlignment.Center;
        _cueAboveText.HorizontalAlignment = HorizontalAlignment.Center;
        // The cue is the way to the answers: nothing moves a person who scrolled up to read, so pressing this shows them what is waiting.
        _cueBelow = Kit.Button("", BringAnswersIntoView, "subtle", tooltip: "Show the answers waiting below");
        _cueBelow.Content = _cueBelowText;
        _cueBelow.MaxWidth = 820;
        _cueBelow.HorizontalAlignment = HorizontalAlignment.Center;
        _cueBelow.VerticalAlignment = VerticalAlignment.Bottom;
        _cueBelow.Padding = new Thickness(12, 6);
        _cueBelow.Margin = new Thickness(0, 0, 0, 28);
        _cueBelow.IsVisible = false;
        AutomationProperties.SetName(_cueBelow, "Answers below the panel");
        body.Children.Add(_cueBelow);
        _cueAbove = new Border
        {
            MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, IsVisible = false, Padding = new Thickness(0, 6), Child = _cueAboveText,
        };
        _cueAbove.Res(Border.BackgroundProperty, "AppBgBrush");
        AutomationProperties.SetName(_cueAbove, "More of this request above");
        body.Children.Add(_cueAbove);
        Grid.SetColumn(_stats, 1);
        body.Children.Add(_stats);
        Grid.SetRow(body, 1);
        view.Children.Add(body);
        Grid.SetRow(composerHost, 2);
        view.Children.Add(composerHost);
        // The conversation list now lives in the always-open sidebar (MainWindow), so the page is just the chat.
        RefreshPlaceholder();
        Refresh();
        return view;
    }

    private Button? _jobButton, _modeButton, _modelButton;
    /// <summary>True when the request box is too narrow for its pills: one pill and a "More" control instead.</summary>
    private bool _composerCompact;

    private void RefreshPlaceholder()
    {
        if (_continue is not null) return;
        _composer.PlaceholderText = Workspace.Mode switch
        {
            Trex.Core.Orchestration.ChatMode.Ask => "Ask a question. Nothing is changed.",
            Trex.Core.Orchestration.ChatMode.Plan => "Describe a plan",
            Trex.Core.Orchestration.ChatMode.Build => "Describe the work to do",
            _ => Workspace.Session is not null && !Workspace.IsRunning ? "Reply" : "Message T-Rex",
        };
    }

    private ScrollViewer? _conversationScroll;
    private FollowScrollView? _conversationFollow;
    private Border? _cueAbove;
    private Button? _cueBelow;
    private TextBlock? _cueAboveText, _cueBelowText;
    internal const string CueAboveText = "Scroll up for the rest of the request";
    internal const string CueBelowText = "Scroll down to answer this request";
    private string? _displayedSession;

    private Control BuildComposerFooter()
    {
        // One quiet row: + holds everything secondary; chips appear only when they say something.
        var plus = Kit.IconButton(Icons.Plus, "Attach a file", () => { });
        plus.Classes.Add("round");
        plus.Click += (_, _) => ShowPlusMenu(plus);
        _modeButton = Chip("Mode", "Auto picks the route. Ask is read-only. Plan writes a plan. Build does the work.", ShowModeMenu);
        _jobButton = Chip("Team", "The Team in use: its rules and recommendations", ShowTeamMenu);
        _modelButton = Chip("Models", "Choose a model for each agent in this project", ShowModelMenu);
        _skillsButton.Classes.Add("chip");
        _skillsButton.Click += async (_, _) => await new SkillPicker(Window).ShowAsync();
        AutomationProperties.SetName(_skillsButton, "Persistent skills for this project or chat");
        _fullAccess.Classes.Add("chip");
        _fullAccess.IsVisible = Workspace.FullAccessActive && !_composerCompact;
        ToolTip.SetTip(_fullAccess, "Turn off Full Access for this project window. " + Trex.Core.Orchestration.FullAccessPolicy.Explanation);
        _fullAccess.Click += async (_, _) => await Workspace.SetFullAccessAsync(false);
        _agentAccess.Classes.Add("chip");
        ToolTip.SetTip(_agentAccess, "An agent's own CLI runs with more access than T-Rex's per-request permissions. Change or turn it off in Settings > Permissions > Agent access.");
        _agentAccess.Click += (_, _) => Window.Navigate("settings");
        RefreshAgentAccess();
        var left = Kit.Wrap(plus, _modeButton, _jobButton, _modelButton, _skillsButton, _contextPill, _fullAccess, _agentAccess);
        left.VerticalAlignment = VerticalAlignment.Center;
        // When the box is too narrow for the pills, one "More" control stands in for the row. A pill is never cut mid-word:
        // the row leaves and a menu takes its place, and every control it holds is in that menu.
        var more = Chip("More", "Mode, team, models, skills and access", ShowComposerMoreMenu);
        more.Content = Kit.Row(4, Kit.Text("More", "small"), Kit.Icon(Icons.ChevronDown, 12, "Text3Brush"));
        more.IsVisible = false;
        left.Children.Add(more);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 0) };
        grid.Children.Add(left);
        grid.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width <= 0) return;
            // One pill and one "More": the mode stays in reach and everything else moves into the menu.
            var compact = args.NewSize.Width < 300;
            if (compact == _composerCompact) return;
            _composerCompact = compact;
            _jobButton.IsVisible = !compact;
            _modelButton.IsVisible = !compact;
            _skillsButton.IsVisible = !compact;
            _contextPill.IsVisible = !compact;
            more.IsVisible = compact;
            _fullAccess.IsVisible = !compact && Workspace.FullAccessActive;
            RefreshAgentAccess();
        };
        Grid.SetColumn(_actions, 1);
        // Microphone and send stay in the bottom-right corner of the box, on the last row, however the pills wrap above them.
        _actions.VerticalAlignment = VerticalAlignment.Bottom;
        grid.Children.Add(_actions);
        SyncPickers();
        RefreshSkillChips();
        return grid;
    }

    private static Button Chip(string name, string tip, Action<Button> open)
    {
        var button = new Button();
        button.Classes.Add("chip");
        button.Click += (_, _) => open(button);
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, tip);
        return button;
    }

    /// <summary>Optional request controls: attachments, team, skills, agents and approvals.</summary>
    private void ShowPlusMenu(Button button)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            return item;
        }
        menu.Items.Add(Item("Attach files...", () => _ = PickAttachmentsAsync()));
        menu.Items.Add(Item("Skills...", () => _ = new SkillPicker(Window).ShowAsync()));
        menu.Items.Add(new Separator());
        var team = new MenuItem { Header = "Team" };
        var teamChoice = Trex.Core.Teams.TeamChoice.For(Workspace.Settings, Workspace.Project);
        team.Items.Add(Choice(Trex.Core.Teams.AutoTeams.Name, teamChoice.IsAuto, () => PickTeam(Trex.Core.Teams.AutoTeams.Id)));
        team.Items.Add(Choice("General work", teamChoice.IsGeneral, () => PickTeam("")));
        foreach (var job in Trex.Core.Teams.DepartmentCustomization.Catalog(Workspace.Settings, Workspace.Project))
        {
            var id = job.Id;
            team.Items.Add(Choice(job.Name, teamChoice.Mode == Trex.Core.Teams.TeamMode.Specific && teamChoice.TeamId == id, () => PickTeam(id)));
        }
        team.Items.Add(new Separator());
        team.Items.Add(Item("Teams page...", () => Window.Navigate("teams")));
        menu.Items.Add(team);
        var agents = new MenuItem { Header = "Agents" };
        agents.Items.Add(Choice("All enabled agents", Workspace.Settings.ActiveTeam.Length == 0, () => PickAgents("")));
        foreach (var saved in Workspace.Settings.Teams)
        {
            var id = saved.Id;
            agents.Items.Add(Choice(saved.Name, Workspace.Settings.ActiveTeam == id, () => PickAgents(id)));
        }
        agents.Items.Add(new Separator());
        agents.Items.Add(Item("Manage agents...", () => Window.Navigate("agents")));
        menu.Items.Add(agents);
        var approvals = new MenuItem { Header = "Approvals" };
        foreach (var mode in new[] { ApprovalMode.AskEveryTime, ApprovalMode.AlwaysApproveSafeWorkspace, ApprovalMode.Smart })
        {
            var captured = mode;
            var item = Choice(Trex.Core.Orchestration.ApprovalRules.ModeLabel(mode), Workspace.Settings.Approvals.Mode == mode, () => { Workspace.SetApprovalMode(captured); SyncPickers(); });
            ToolTip.SetTip(item, Trex.Core.Orchestration.ApprovalRules.ModeDescription(mode));
            approvals.Items.Add(item);
        }
        approvals.Items.Add(new Separator());
        var approvalsFullAccess = new MenuItem { Header = "Full Access for this folder", ToggleType = MenuItemToggleType.CheckBox, IsChecked = Workspace.FullAccessActive };
        ToolTip.SetTip(approvalsFullAccess, "Let the AI work here without asking each time.");
        approvalsFullAccess.Click += async (_, _) => { await Workspace.SetFullAccessAsync(!Workspace.FullAccessActive); _fullAccess.IsVisible = Workspace.FullAccessActive && !_composerCompact; SyncPickers(); };
        approvals.Items.Add(approvalsFullAccess);
        approvals.Items.Add(Item("Permissions...", () => _ = PermissionsView.ShowAsync(Window, SyncPickers)));
        menu.Items.Add(approvals);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Open project folder...", () => _ = Window.PickProjectAsync()));
        menu.Open(button);
    }

    private static string ModeText(Trex.Core.Orchestration.ChatMode mode) => mode switch
    {
        Trex.Core.Orchestration.ChatMode.Ask => "Ask",
        Trex.Core.Orchestration.ChatMode.Plan => "Plan",
        Trex.Core.Orchestration.ChatMode.Build => "Build",
        _ => "Auto",
    };

    /// <summary>The narrow box's one control: the same choices the pill row carries, in a menu.</summary>
    private void ShowComposerMoreMenu(Button anchor)
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action click) { var item = new MenuItem { Header = header }; item.Click += (_, _) => click(); return item; }
        menu.Items.Add(Item("Mode…", () => ShowModeMenu(anchor)));
        menu.Items.Add(Item("Team…", () => ShowTeamMenu(anchor)));
        menu.Items.Add(Item("Models…", () => ShowModelMenu(anchor)));
        menu.Items.Add(Item("Skills…", () => _ = new SkillPicker(Window).ShowAsync()));
        if (Workspace.FullAccessActive) menu.Items.Add(Item("Turn off Full Access", () => _ = Workspace.SetFullAccessAsync(false)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Attach files…", () => _ = PickAttachmentsAsync()));
        anchor.ContextMenu?.Close();
        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    private void ShowModeMenu(Button button)
    {
        var menu = new ContextMenu();
        foreach (var (mode, help) in new[]
        {
            (Trex.Core.Orchestration.ChatMode.Auto, "Auto: T-Rex decides whether to answer, plan or do the work"),
            (Trex.Core.Orchestration.ChatMode.Ask, "Ask: answers and explains, changes nothing"),
            (Trex.Core.Orchestration.ChatMode.Plan, "Plan: inspects and writes a plan, changes nothing"),
            (Trex.Core.Orchestration.ChatMode.Build, "Build: the team does the work"),
        })
        {
            var captured = mode;
            menu.Items.Add(ModeItem(help, Workspace.Mode == mode, () => Workspace.SetMode(captured)));
        }
        menu.Open(button);
    }



    /// <summary>
    /// One mode in the popup. The text wraps inside the popup instead of running off its edge: the option a person is on
    /// (Auto) is the longest one, and it was the only one that could not be read to the end.
    /// </summary>
    internal static MenuItem ModeItem(string help, bool selected, Action pick)
    {
        var item = Choice("", selected, pick);
        var label = Kit.Text(help, "small");
        label.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        label.MaxWidth = 300;
        item.Header = label;
        return item;
    }

    private static Control MenuLabel(string text, string? icon = null) =>
        Kit.Row(4, icon is null ? null : Kit.Icon(icon, 13), Kit.Text(text, "small"), Kit.Icon(Icons.ChevronDown, 11, "Text3Brush"));

    private static MenuItem Choice(string header, bool selected, Action pick)
    {
        var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = selected };
        item.Click += (_, _) => pick();
        return item;
    }

    private void ShowTeamMenu(Button button) => _ = TeamSelectionDialog.SelectAsync(Workspace, Window.Dialogs, team => PickTeam(team?.Id ?? ""));

    private IReadOnlyList<Trex.Core.Connections.ConnectionItem> TeamConnections(Trex.Core.Teams.JobTeam team)
    {
        var all = Workspace.Connections();
        return Trex.Core.Teams.DepartmentCustomization.SourceTeamIds(Workspace.Settings, team)
            .SelectMany(id => Trex.Core.Connections.ConnectionService.ForTeam(all, id))
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void PickTeam(string id)
    {
        if (Workspace.Project is { } project)
        {
            Trex.Core.Teams.DepartmentCustomization.SelectProjectTeam(project, id);


            Workspace.Core.SettingsStore.SaveProject(project);
        }
        else Workspace.Settings.ActiveJobTeam = id;
        Workspace.SaveSettings();
        SyncPickers();
        RefreshAgents();
        RefreshWelcome();
        RefreshSkillChips();
        RefreshTipsSoon();
    }

    private async void ShowModelMenu(Button button)
    {
        // Members() is shared and cached for the UI thread; the fallback list is read from settings, so nothing here waits on a process or a disk.
        var agents = Workspace.Members().Select(member => member.Adapter).DistinctBy(adapter => adapter.Id).ToArray();
        if (agents.Length == 0)
            agents = Workspace.Settings.EnabledAgents.Select(Workspace.Core.Registry.Get).OfType<IAgentAdapter>().ToArray();
        await ModelPicker.ShowAsync(Window, Workspace, agents, Workspace.Project);
        SyncPickers();
    }

    private void PickAgents(string id)
    {
        Workspace.Settings.ActiveTeam = id;
        Workspace.SaveSettings();
        RefreshAgents();
    }

    /// <summary>The part of a model selection the pill can hold: the model label, plus a model problem when there is one.</summary>
    private static string ShortModel(string selection)
    {
        var parts = selection.Split(" · ", StringSplitOptions.TrimEntries);
        return parts.Length > 1 && parts[^1].Equals("Model problem", StringComparison.OrdinalIgnoreCase)
            ? parts[0] + " · Model problem"
            : parts[0];
    }

    /// <summary>Keeps the chips in step when the Team or mode is changed elsewhere (Teams page, Settings, tips).</summary>
    private void SyncPickers()
    {
        using var perfTiming = PerfDiagnostics.Time("home.pickers");
        if (_modeButton is not null) _modeButton.Content = MenuLabel(ModeText(Workspace.Mode));
        if (_modelButton is not null)
        {
            var members = Workspace.Members();
            var selections = members.Where(member => member.Adapter is not ProviderAdapter).Select(member =>
            {
                // Same complete label (family, version, effort) as the agent cards.
                var provider = member.Provider?.Name ?? member.Adapter.Provider;
                return CardModelLabel(member) + " · " + provider + (member.ModelConfigurationProblem.Length > 0 ? " · Model problem" : "");
            }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var refreshing = members.Any(member => Workspace.IsRefreshingModels(member.Id));
            // The pill carries the short form - the model, and only the model. Provider, reasoning effort and any model
            // problem stay in the tooltip, so the pill shortens instead of being cut mid-word.
            var label = (selections.Count == 1 ? ShortModel(selections[0]) : "Models") + (refreshing ? " · Refreshing…" : "");
            _modelButton.Content = Kit.Row(4, refreshing ? Kit.Icon(Icons.Refresh, 13) : null,
                Kit.Text(label, "small").Trimmed(220), Kit.Icon(Icons.ChevronDown, 11, "Text3Brush"));
            ToolTip.SetTip(_modelButton, selections.Count > 0 ? string.Join("\n", selections) : "Choose models, providers and reasoning settings.");
        }
        var team = Trex.Core.Teams.DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        if (_jobButton is not null)
        {
            _jobButton.IsVisible = true;
            _jobButton.Content = Kit.Row(5, Kit.Icon(Icons.Team, 13), Kit.Text(Trex.Core.Teams.TeamChoice.For(Workspace.Settings, Workspace.Project).IsAuto ? "Team · " + Trex.Core.Teams.AutoTeams.Name : team is null ? "Team" : "Team · " + team.Name, "small").Trimmed(200),
                Kit.Icon(Icons.ChevronDown, 11, "Text3Brush"));
            ToolTip.SetTip(_jobButton, Trex.Core.Orchestration.AccessAxes.AutoExplanation);
        }
    }

    // ------------------------------------------------------------ attachments

    private async Task PickAttachmentsAsync()
    {
        if (Workspace.IsRunning) return;
        var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Attach files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Files T-Rex can attach") { Patterns = [.. AttachmentService.AttachPatterns] }],
        });
        AddAttachments(files.Select(file => file.TryGetLocalPath()).OfType<string>());
    }

    private async Task PasteAttachmentsAsync()
    {
        if (Workspace.IsRunning || TopLevel.GetTopLevel(_composer)?.Clipboard is not { } clipboard) return;
        try
        {
            var files = await clipboard.TryGetFilesAsync();
            if (files is { Length: > 0 }) { AddAttachments(files.Select(file => file.TryGetLocalPath()).OfType<string>()); return; }
            using var bitmap = await clipboard.TryGetBitmapAsync();
            if (bitmap is null) return;
            var folder = Path.Combine(Workspace.Core.Platform.Paths.DataRoot, "attachments", "pasted");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            bitmap.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            AddAttachments([path]);
        }
        catch (Exception ex) { Workspace.Core.Log.Error("paste_attachment_failed", ex); }
    }

    public void AddAttachments(IEnumerable<string> paths)
    {
        var refused = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) { refused.Add($"{Path.GetFileName(path)} is a folder, so it cannot be attached"); continue; }
            if (!File.Exists(path) || Workspace.PendingAttachments.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (AttachmentService.Classify(path) == AttachmentKind.Unsupported) { refused.Add($"{Path.GetFileName(path)}: this file type cannot be attached"); continue; }
            if (Workspace.PendingAttachments.Count >= 20) { refused.Add($"{Path.GetFileName(path)}: only 20 files can be attached at once"); continue; }
            Workspace.PendingAttachments.Add(path);
        }
        if (refused.Count > 0) Window.Toast(refused.Count == 1 ? "1 file not attached" : $"{refused.Count} files not attached", string.Join("; ", refused), ToastKind.Info);
    }

    private readonly Dictionary<string, AttachmentPreviewCard> _attachmentCards = new(StringComparer.OrdinalIgnoreCase);
    private Button? _reattach;

    private void RefreshChips()
    {
        if (_reattach is not null) { _chips.Children.Remove(_reattach); _reattach = null; }
        var paths = Workspace.PendingAttachments.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var obsolete in _attachmentCards.Keys.Where(path => !paths.Contains(path)).ToArray())
        {
            var card = _attachmentCards[obsolete];
            _chips.Children.Remove(card); card.Dispose(); _attachmentCards.Remove(obsolete);
        }
        foreach (var path in Workspace.PendingAttachments)
        {
            if (_attachmentCards.ContainsKey(path)) continue;
            var attachment = new Attachment { Path = path, Name = Path.GetFileName(path), Kind = AttachmentService.Classify(path) };
            var card = new AttachmentPreviewCard(Workspace.Core, attachment, () => Window.WorkspacePanel.Open(path), () => Workspace.PendingAttachments.Remove(path));
            _attachmentCards.Add(path, card); _chips.Children.Add(card);
        }
        // The previous chat's files were cleared on purpose; offering them back keeps that safe and still convenient.
        if (Workspace.PendingAttachments.Count == 0 && Workspace.LastChatAttachments.Count > 0)
        {
            var names = string.Join(", ", Workspace.LastChatAttachments.Select(Path.GetFileName));
            _reattach = Kit.Button("Re-attach " + names, () => AddAttachments(Workspace.LastChatAttachments), "subtle");
            AutomationProperties.SetName(_reattach, "Re-attach the last chat's files");
            _chips.Children.Add(_reattach);
        }
        _chips.IsVisible = _chips.Children.Count > 0;
    }
    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024d / 1024:0.#} MB",
        >= 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} bytes",
    };

    /// <summary>Starts a fresh conversation (keeps the team, skills and attachments).</summary>
    /// <summary>
    /// Asked once per folder: trust it for full agent access, or stay in Restricted mode. Trust is saved with the folder, so agents inside it
    /// stop asking before every file write and command.
    /// </summary>
    /// <summary>
    /// The folder-trust question. A trusted folder turns Full Access on for it (Workspace.FullAccessActive), so the text says what Full Access
    /// does, not less.
    /// </summary>
    /// <summary>The technical detail behind "What this means": what the grant does and what it does not cover.</summary>
    internal const string TrustBannerDetail =
        "Trusting it turns on Full Access here. " + Trex.Core.Orchestration.FullAccessPolicy.GrantConsequences + " "
        + "T-Rex's confirmations for payments, credentials and publishing cover only its own tools, not a command an agent runs in its own shell. "
        + "Asking each time keeps T-Rex's approvals.";

    internal const string TrustBannerText =
        "Let the AI change files and run commands in this folder without asking each time?";

    /// <summary>
    /// The two answers, in words that make them two answers to one question rather than a yes and a no. "Restricted mode" described the absence
    /// of the grant; what the app actually does in that mode is ask first, which is a thing, not the lack of one.
    /// </summary>
    internal const string TrustBannerTrustLabel = "Trust this folder";
    internal const string TrustBannerRestrictedLabel = "T-Rex asks each time";
    internal const string TrustBannerRestrictedHint = "T-Rex asks before it writes or runs anything. Change what it allows on the Permissions page.";

    /// <summary>
    /// The folder-trust question, asked once per folder: one line with the question on the left and its two answers on the
    /// right, and the detail behind the same disclosure arrow the rest of Home uses. It is a strip the height of the run
    /// header, not a card above the work, so a notice never pushes the run down the page.
    /// </summary>
    /// <summary>
    /// One notice in the shape every notice on Home uses: the same margins, padding, radius and surface as the run header,
    /// so notices stack as one quiet area instead of separate announcements. A notice is one line: what it says on the
    /// left, its answers on the right, and anything longer behind a disclosure inside it.
    /// </summary>
    internal static Border NoticeStrip(Control line, string name)
    {
        var strip = new Border
        {
            Child = line,
            Margin = new Thickness(Kit.Space4, Kit.Space1, Kit.Space4, Kit.Space1),
            Padding = new Thickness(Kit.Space3, 6, Kit.Space2, 6),
        };
        strip.Classes.Add("panel");
        AutomationProperties.SetName(strip, name);
        return strip;
    }

    /// <summary>Adds one line to the notice area. The caller keeps the strip when it has to show or hide it later.</summary>
    internal Border AddNotice(Control line, string name)
    {
        var notice = NoticeStrip(line, name);
        _notices.Children.Add(notice);
        return notice;
    }

    /// <summary>
    /// The folder-trust question, asked once per folder: one line with the question on the left and its two answers on the
    /// right, and the detail behind the same disclosure arrow the rest of Home uses. It is a strip the height of the run
    /// header, not a card above the work, so a notice never pushes the run down the page.
    /// </summary>
    private void BuildTrustBanner()
    {
        // The same label level as the run header's own state, so the two strips speak once each instead of competing; the
        // answers below it are the only thing at body size, which is where the action belongs.
        var question = Kit.Text("Do you trust this folder?", "small", "TextBrush");
        question.FontWeight = FontWeight.SemiBold;
        question.VerticalAlignment = VerticalAlignment.Center;
        // Neither answer is the app's default: trusting the folder and staying restricted carry the same weight.
        var trust = Kit.Button(TrustBannerTrustLabel, () => { Workspace.SetFolderTrust(true); RefreshTrustBanner(); }, "subtle", Icons.Check);
        var restricted = Kit.Button(TrustBannerRestrictedLabel, () => { Workspace.SetFolderTrust(false); RefreshTrustBanner(); }, "subtle", tooltip: TrustBannerRestrictedHint);
        AutomationProperties.SetName(trust, "Trust this folder for routine file access");
        AutomationProperties.SetName(restricted, "Keep this folder in restricted mode");
        var answers = Kit.Row(2, trust, restricted);
        answers.VerticalAlignment = VerticalAlignment.Center;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        line.Children.Add(question);
        Grid.SetColumn(answers, 1);
        line.Children.Add(answers);
        // Beside the question while there is room for both, under it when there is not: a narrow strip must never squeeze the
        // question into one letter a line, which is what a star column with no floor does to a wrapping label.
        var stacked = false;
        void Arrange(bool narrow)
        {
            stacked = narrow;
            Grid.SetRow(answers, narrow ? 1 : 0);
            Grid.SetColumn(answers, narrow ? 0 : 1);
            Grid.SetColumnSpan(answers, narrow ? 2 : 1);
            answers.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            answers.Margin = narrow ? new Thickness(0, Kit.Space1, 0, 0) : new Thickness(Kit.Space3, 0, Kit.Space1, 0);
        }
        Arrange(false);
        line.SizeChanged += (_, change) =>
        {
            var narrow = change.NewSize.Width < 520;
            if (narrow != stacked) Arrange(narrow);
        };
        // The sentence and the technical detail stay together behind one arrow: the line says what is asked and what each
        // answer does, and the explanation is one click away rather than three sentences above the work.
        var detail = Kit.Column(6, Kit.Text(TrustBannerText, "small"), Kit.Text(TrustBannerDetail, "caption"));
        _trustBanner = AddNotice(Ui.Disclosure.Create(line, detail, "what trusting this folder means"), "Folder trust");
        _trustBanner.IsVisible = false;
        RefreshTrustBanner();
    }

    private void RefreshTrustBanner()
    {
        _trustBanner.IsVisible = Workspace.NeedsTrustDecision;
        if (Workspace.Project is { } project) ToolTip.SetTip(_trustBanner, Trex.Core.Runtime.Redactor.ForReading(project.Path));
    }

    public void NewConversation()
    {
        Workspace.ClearSession();
        if (Workspace.IsRunning) return;
        SwitchComposerToOpenChat();
        _continue = null;
        RefreshPlaceholder();
        Refresh();
        _composer.Focus();
    }

    /// <summary>
    /// Puts a saved draft back, and only while the box is still empty and untouched. The project finishes being read a moment after the window
    /// opens, and this used to write the saved draft into the box whenever that happened: a person who started typing in that moment had their
    /// sentence replaced mid-word and the draft dropped in at the caret, which is how one sentence came out as three interleaved copies.
    /// </summary>
    internal void RestoreDraft(string draft)
    {
        if (_composerTouched || !string.IsNullOrEmpty(_composer.Text)) return;
        _composer.Text = draft;
        _composerTouched = false;
    }

    /// <summary>
    /// The composer belongs to one chat. When the open chat changes, the box shows that chat's own unsent text and nothing else: what was
    /// typed in another chat never travels here, and a draft is still in the box when its own chat is opened again.
    /// </summary>
    private void SwitchComposerToOpenChat()
    {
        if (Workspace.ComposerChatId == _composerChatId) return;
        _composerChatId = Workspace.ComposerChatId;
        _composer.Text = Workspace.DraftFor(_composerChatId);
        _composerTouched = false;
    }

    /// <summary>True for a click that landed on the composer box rather than on a control inside it.</summary>
    internal static bool ShouldFocusComposer(object? source) =>
        source is Visual visual
        && visual.FindAncestorOfType<TextBox>(includeSelf: true) is null
        && visual.FindAncestorOfType<Button>(includeSelf: true) is null
        && visual.FindAncestorOfType<ComboBox>(includeSelf: true) is null
        && visual.FindAncestorOfType<ToggleSwitch>(includeSelf: true) is null;

    public void FocusComposer(bool clear = false)
    {
        if (clear && !Workspace.IsRunning) _composer.Text = "";
        _composer.Focus();
    }

    public void SetRequest(string text)
    {
        _composer.Text = text;
        _composer.Focus();
    }

    public override void OnShown() { SyncPickers(); Refresh(); }

    private bool _sending;

    private async Task SendAsync()
    {
        // A double click or Enter pressed twice must not start two requests.
        if (_sending || string.IsNullOrWhiteSpace(_composer.Text)) return;
        if (_composer.Text.TrimStart().StartsWith('/') && await TryRunSlashAsync(_composer.Text))
        {
            // A command that forwards its text (/plan build X) has already sent and cleared it; otherwise clear the command word.
            if (_composer.Text.TrimStart().StartsWith('/')) { _composer.Text = ""; Workspace.SaveDraft(""); }
            return;
        }
        if (Workspace.IsRunning)
        {
            // Live steering is explicit: the first send shows a Steer card, the second (Enter again or the button) commits it.
            if (_steerText.Length == 0) { ShowSteerPrompt((_composer.Text ?? "").Trim()); return; }
            CommitSteer();
            return;
        }
        _sending = true;
        try
        {
            var text = _composer.Text ?? "";
            Workspace.SaveState();
            var team = Workspace.Settings.ActiveTeam.Length > 0 ? Workspace.Settings.ActiveTeam : null;
            // Like a chat app: a message sent while a conversation is open continues it.
            var continueFrom = _continue;
            if (await Workspace.StartAsync(text, team, continueFrom: continueFrom))
            {
                if (_composer.Text == text) _composer.Text = "";
                else Workspace.SaveDraft(_composer.Text ?? "");
                _continue = null;
                RefreshPlaceholder();
            }
        }
        finally
        {
            _sending = false;
            Refresh();
        }
    }

    // ---------------------------------------------------------------- steering

    internal void ShowSteerPromptForTest(string text) => ShowSteerPrompt(text);
    internal LiveActivityHeader? LiveHeaderForTest => _liveHeader;

    private void ShowSteerPrompt(string text)
    {
        _steerText = text;
        var preview = Kit.Text(text.Length > 220 ? text[..220] + "…" : text, "small");
        preview.TextWrapping = TextWrapping.Wrap;
        var steer = Kit.Button("Send it now", CommitSteer, "primary", Icons.Send, "Send this to the running task now. Nothing is stopped.");
        var queue = Kit.Button("Send after it finishes", () => { Workspace.QueueComposerMessage(_composer.Text, "busy"); HideSteerPrompt(); RefreshConnectionStatus(); }, "subtle");
        var discard = Kit.Button("Cancel", () => { HideSteerPrompt(); _composer.Focus(); }, "subtle");
        var card = new Border { Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Child = Kit.Column(6, Kit.Text("Send this to the task that is running?", "small"), preview, Kit.Row(6, steer, queue, discard)) };
        card.Classes.Add("panel");
        AutomationProperties.SetName(card, "Confirm sending while the task runs");
        _steerPrompt.Content = card;
        _steerPrompt.IsVisible = true;
    }

    private void HideSteerPrompt()
    {
        _steerText = "";
        _steerPrompt.Content = null;
        _steerPrompt.IsVisible = false;
    }

    private void CommitSteer()
    {
        var text = (_composer.Text ?? "").Trim();
        HideSteerPrompt();
        if (text.Length == 0) return;
        if (!Workspace.IsRunning) { _ = SendAsync(); return; }
        if (Workspace.Steer(text) is null) { Workspace.QueueComposerMessage(text, "busy"); RefreshConnectionStatus(); return; }
        _composer.Text = "";
        Workspace.SaveDraft("");
        RefreshConnectionStatus();
    }

    /// <summary>The steering exchanges of the open conversation, in the chat stream right after the live work.</summary>
    private void RefreshSteerStream()
    {
        var current = Workspace.Session?.Id ?? "";
        var key = current + ":" + Workspace.SteerTurns.Count(item => item.SessionId == current);
        if (key == _steerKey) return;
        _steerKey = key;
        _steerStream.Children.Clear();
        foreach (var turn in Workspace.SteerTurns.Where(item => item.SessionId == current))
        {
            var label = Kit.Text(turn.Kind == Trex.Core.Orchestration.SteerKind.Status ? "Status question" : "Sent while it was running", "caption");
            var text = Kit.Selectable(turn.Text, "body");
            text.TextWrapping = TextWrapping.Wrap;
            var bubble = new Border { Child = Kit.Column(2, label, text), Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 680 };
            bubble.Res(Border.BackgroundProperty, "AccentSoftBrush");
            AutomationProperties.SetName(bubble, "Your steering message");
            var reply = Kit.Selectable(turn.Reply, "body");
            reply.TextWrapping = TextWrapping.Wrap;
            var answer = Kit.Row(8, Kit.Avatar("T-Rex", 20), Kit.Column(2, Kit.Text("T-Rex · " + turn.At.ToLocalTime().ToString("T"), "caption"), reply));
            answer.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(answer, "T-Rex reply to steering");
            _steerStream.Children.Add(bubble);
            _steerStream.Children.Add(answer);
        }
        _steerStream.IsVisible = _steerStream.Children.Count > 0;
    }

    // ---------------------------------------------------------------- refresh

    private void Refresh()
    {
        using var perfTiming = PerfDiagnostics.Time("home.refresh");
        PerfDiagnostics.Mark("home.refresh");
        _composer.IsEnabled = true;
        if (_displayedSession != Workspace.Session?.Id)
        {
            _displayedSession = Workspace.Session?.Id;
            _conversationFollow?.Reset();
            // The totals belong to the open chat. The column only ever resynced on its own tick, and that tick stops when nothing is
            // running, so after a switch it kept drawing the previous chat's numbers.
            _stats?.Sync();
        }
        RefreshWelcome();
        RefreshThread();
        RefreshUserBubble();
        RefreshSteerStream();
        RefreshSkillChips();
        RefreshTipsSoon();
        RefreshActions();
        RefreshConnectionStatus();
        RefreshAgents();
        RefreshQuestion();
        RefreshLive();
        RefreshResult();
        RefreshRunSetup();
        if (Workspace.IsRunning) _clock.Start(); else _clock.Stop();
        // Empty sections take no space.
        RefreshInterrupted();
        foreach (var slot in new[] { _welcome, _interrupted, _userBubble, _question, _live, _result }) slot.IsVisible = slot.Content is not null;
        _conversationFollow?.ContentChanged();
    }

    private bool _setupPending;

    /// <summary>Coalesces the events that change the strip into one redraw per frame or so.</summary>
    private void RefreshRunSetupSoon()
    {
        if (_setupPending) return;
        _setupPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _setupPending = false; RefreshRunSetup(); }, TimeSpan.FromMilliseconds(120));
    }

    /// <summary>
    /// The two shapes of the skills strip. Before a run it shows only when nothing is running, no chat is on screen and nothing is
    /// waiting for an answer, so it can never push a card or a question down the page. While a run is live it sits in the composer
    /// column below the conversation, so it takes no height from the reading area above it and no press target moves.
    /// </summary>
    private void RefreshRunSetup()
    {
        if (RunSetupReading.During(Workspace) is { } during)
        {
            _setupStrip.Hide();
            _runStrip.Show(during, Workspace.SwitchSkillOffForRun);
            return;
        }
        _runStrip.Hide();
        if (Workspace.IsRunning || Workspace.Session is not null || Workspace.PendingApprovals.Count > 0 || Workspace.Question is not null)
        {
            _setupStrip.Hide();
            return;
        }
        _setupStrip.Show(RunSetupReading.Before(Workspace, _composer.Text ?? ""));
    }

    private bool _chipsPending, _livePending;
    private string _rosterKey = "", _planKey = "";
    private Trex.Core.Sessions.SessionStatus? _planStatus;

    /// <summary>
    /// What the agent roster depends on: the session, the agents in it, the configured agents and the chat selection.
    /// A runtime event changes none of them, so a fast event stream no longer rebuilds the roster.
    /// </summary>
    public static string RosterKey(Session? session, int chatAgents, int configuredAgents) =>
        $"{session?.Id}|{string.Join(",", session?.Agents ?? [])}|{configuredAgents}|{chatAgents}";

    /// <summary>What the plan bar depends on: the task set and each task's own state. Not the event sequence.</summary>
    public static string PlanKey(Session? session) => session is null ? ""
        : $"{session.Id}|{session.Tasks.Count}|{string.Join(",", session.Tasks.Select(task => task.Id + ":" + task.State + ":" + task.Attempts))}";
    private string? _questionId;

    private void RefreshLiveSoon()
    {
        if (_livePending) return;
        _livePending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _livePending = false; RefreshLive(); }, TimeSpan.FromMilliseconds(50));
    }

    /// <summary>The skills chip follows the message being typed (debounced).</summary>
    private void RefreshChipsSoon()
    {
        if (_chipsPending) return;
        _chipsPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _chipsPending = false; RefreshSkillChips(); }, TimeSpan.FromMilliseconds(400));
    }

    /// <summary>Stopping a run asks first, and the confirmation is the same one every surface uses.</summary>
    private async Task StopRunAsync()
    {
        if (!await Workspace.ConfirmStopAsync()) return;
        Workspace.Cancel();
    }

    private void RefreshActions()
    {
        // Built off-screen first: whatever fails while building, the Send button and the left-hand toolbar always stay on screen.
        var built = new List<Control>();
        if (Workspace.IsRunning)
        {
            // One control stops a run, and it lives here, where the person's hand already is. It says Stop because that is what it does, and
            // it asks first. The header reports state and carries nothing pressable, so there is exactly one Stop on the screen and one word
            // for the action. If pause-and-resume becomes a real capability it goes behind this control, not beside it.
            var stop = Kit.Button("", () => _ = StopRunAsync(), "round", Icons.Stop, "Stop this run");
            AutomationProperties.SetName(stop, "Stop this run");
            built.Add(stop);
            // A stop that the agent has not confirmed yet offers one way out: stop waiting and close.
            if (Workspace.StopUnconfirmed)
            {
                // The stop has not been confirmed. Nothing is closed on the person's behalf: they choose to stop waiting, and the words say
                // the process may still be finishing.
                var close = Kit.Button("Stop waiting and close this", () => Workspace.CloseStopped(), "subtle", Icons.Stop);
                AutomationProperties.SetName(close, "Stop waiting and close this");
                built.Add(close);
            }
        }
        // While dictating, the recording strip gets its own row above the toolbar, so it can never squeeze the chips or Send out of view.
        Control voice;
        try { voice = VoiceControl(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Workspace.Core.Log.Error("voice_control_failed", ex);
            ForgetDictation();
            voice = VoiceControl();
        }
        if (IsDictating) { _voiceRow.Content = voice; _voiceRow.IsVisible = true; }
        else { _voiceRow.Content = null; _voiceRow.IsVisible = false; built.Add(voice); }
        var send = Kit.Button("", () => _ = SendAsync(), "primary round", Icons.Send, "Send (Enter)");
        AutomationProperties.SetName(send, "Send");
        built.Add(send);
        _actions.Children.Clear();
        _actions.IsVisible = true;
        foreach (var control in built) _actions.Children.Add(control);
        // Only a run that the connection actually ended may offer to save the message. The old test asked whether the last
        // run carried a transport code, and a run that finished can carry one from an attempt that was retried and
        // recovered, so a finished run offered "Save for later" and said its connection was interrupted.
        if (!Workspace.IsRunning && InterruptedRun() is { } interruptedRun
            && ProviderConnectionStatus.IsTransportInterruption(interruptedRun.ProviderFailureCode))
            _actions.Children.Add(Kit.Button("Save for later", () =>
            {
                if (string.IsNullOrWhiteSpace(_composer.Text)) return;
                Workspace.QueueComposerMessage(_composer.Text, "connection");
                RefreshConnectionStatus();
            }, "subtle"));
    }

    /// <summary>
    /// The run the connection ended, if there is one. A run that delivered a result is not it, however its transport
    /// attempts went: the outcome is what the person is looking at, and a recovered attempt leaves its code behind.
    /// </summary>
    private RunRecord? InterruptedRun() => ConnectionEndedRun(Workspace.Session);

    /// <summary>
    /// The same rule for a caller that holds the run's fields rather than the session: an interruption is the state of the screen
    /// only while it is not running, the run did not succeed, and the code is the connection's. Kept because the two lanes fixed
    /// this from opposite ends and the field form is the one the interruption tests read.
    /// </summary>
    internal static bool ConnectionInterruptionIsCurrent(bool running, SessionStatus status, string? failureCode) =>
        !running && !SessionStatusText.IsSuccessful(status) && ProviderConnectionStatus.IsTransportInterruption(failureCode);

    /// <summary>
    /// The run a connection banner may speak for: the session ended interrupted or failed, and its last run did not
    /// deliver a result. A run that finished is excluded however its attempts went, a run the person stopped is excluded
    /// because nothing was lost, and a run that never started is excluded because it was never connected.
    /// </summary>
    internal static RunRecord? ConnectionEndedRun(Session? session) => session is { } value
        && value.Status is SessionStatus.Interrupted or SessionStatus.Failed
        ? value.Runs.LastOrDefault(run => run.Outcome is not (nameof(RunOutcome.Ok) or nameof(RunOutcome.Cancelled)))
        : null;

    private void RefreshConnectionStatus()
    {
        using var perfTiming = PerfDiagnostics.Time("home.connection");
        var liveConnection = Workspace.IsRunning ? Workspace.LiveEvents.LastOrDefault(item =>
            item.Activity.NativeType is "provider_reconnecting" or "provider_connection_restored")?.Activity.Text : null;
        // The saved message was queued because the network was down: say once that it can be sent now, instead of only changing a line.
        if (liveConnection is null && Workspace.TakeNetworkRestoredNotice())
            Window.Toast("Network available", "Your saved message can be sent now.", ToastKind.Success);
        var status = liveConnection ?? (Workspace.DraftQueueReason switch
        {
            "network" when !Workspace.NetworkAvailable() => "Offline · Message saved. Send when connected.",
            "network" => "Network available · Send to submit your saved message.",
            "busy" when Workspace.IsRunning => "Request running · Messages you send now steer it.",
            "busy" => "Message saved for later · Send to submit.",
            "connection" => "Message saved for later · Send when the provider is available.",
            // The folder is held by another chat: the reason stays on screen until that chat finishes, instead of a toast that vanished.
            _ when Workspace.SendBlockedReason.Length > 0 => Workspace.SendBlockedReason,
            "draft" => "Message remains in the composer.",
            _ when Workspace.Session?.Status == SessionStatus.ExecutionReview => "Check the files from the last task before running it again.",
            _ when !Workspace.IsRunning && InterruptedRun() is { } run => ProviderConnectionStatus.Describe(run),
            _ => "",
        });
        if (_connection.Text == status) return;
        _connection.Text = status;
        _connection.IsVisible = status.Length > 0;
    }

    private void RefreshAgents() { SyncPickers(); RefreshAgentRosterSoon(); }

    private void RefreshQuestion()
    {
        if (Workspace.Question is not { } question) { _question.Content = null; _questionId = null; return; }
        var key = question.Id + ":" + question.CurrentIndex + ":" + question.Completed + ":" + Workspace.IsRunning;
        if (_questionId == key && _question.Content is not null) return;
        _questionId = key;
        _question.Content = new InteractiveQuestionView(Workspace, question);
        _question.IsVisible = true;
        _conversationFollow?.ContentChanged();
    }

    /// <summary>
    /// True while the newest card that needs an answer has its top above the visible area: the page then says there is more, instead of a card
    /// that looks complete because the part that would say otherwise is out of sight.
    /// </summary>
    private void RefreshAnswerCue()
    {
        if (_cueAbove is null || _cueBelow is null) return;
        var answers = AnswersOfNewestCard();
        var panel = _conversationScroll;
        var top = answers is null || panel is null ? null : answers.TranslatePoint(new Point(0, 0), panel);
        // The state that strands someone is the answers not fully inside the panel: below it is where the composer hides them, above it is where a card
        // taller than the panel puts them. The cue says which way to go, and it is on the edge they are past.
        var below = top is { } low && panel is not null && low.Y + answers!.Bounds.Height > panel.Viewport.Height + 1;
        var above = top is { } high && high.Y < -1;
        if (below) _cueBelowText.Text = _approvalCards.Children.Count == 1
            ? "1 answer waiting below - press to show it"
            : _approvalCards.Children.Count + " answers waiting below - press to show them";
        else _cueBelowText.Text = CueBelowText;
        if (_cueBelow.IsVisible != below) _cueBelow.IsVisible = below;
        if (_cueAbove.IsVisible != above) _cueAbove.IsVisible = above;
    }

    /// <summary>The button that answers the newest pending card, or null when the newest card carries no such button.</summary>
    private Button? AnswersOfNewestCard() => _approvalCards.Children.Count == 0
        ? null
        : _approvalCards.Children[^1].GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => AutomationProperties.GetName(button) == "Allow once");

    public static (string Text, Tone Tone, string Icon) StatusLook(SessionStatus status, bool productionReady = false, string reviewStatus = "", bool declined = false) => status switch
    {
        SessionStatus.Running => ("Working", Tone.Accent, Icons.Refresh),
        SessionStatus.Paused => ("Paused", Tone.Warning, Icons.Pause),
        SessionStatus.Stopping => ("Stopping", Tone.Warning, Icons.Pause),
        SessionStatus.WaitingForInput => ("Needs your answer", Tone.Warning, Icons.Question),
        SessionStatus.WaitingForApproval => ("Needs your approval", Tone.Warning, Icons.Lock),
        SessionStatus.ExecutionReview => ("Needs a review", Tone.Warning, Icons.Lock),
        SessionStatus.Complete or SessionStatus.CompleteWithFallback => (SessionStatusText.Label(status, productionReady, reviewStatus), Tone.Success, Icons.Check),
        // The result is there, but its review is not: a green check would say the opposite of the words beside it.
        SessionStatus.OutputReadyReviewIncomplete => (SessionStatusText.Label(status, productionReady, reviewStatus), Tone.Warning, Icons.Alert),
        SessionStatus.Partial or SessionStatus.Unverified => (SessionStatusText.Label(status), Tone.Warning, Icons.Alert),
        SessionStatus.Cancelled or SessionStatus.Interrupted => (SessionStatusText.Label(status, declined: declined), Tone.Neutral, Icons.Stop),
        _ => (SessionStatusText.Label(status), Tone.Danger, Icons.Close),
    };

    private HomeLiveView? _homeWork;
    // True once the person has typed in the composer, so a late draft restore cannot overwrite or interleave what they wrote.
    private bool _composerTouched;
    /// <summary>
    /// The one-second clock. Only the elapsed-time text depends on it, so only that text is updated;
    /// approvals, the roster, the plan list and the activity rows refresh from workspace events.
    /// </summary>
    private void RefreshClock()
    {
        using var perfTiming = PerfDiagnostics.Time("home.clock");
        PerfDiagnostics.Mark("home.clock");
        _planBar?.Refresh(Workspace.Session, Workspace.IsRunning, Workspace.OpenChatAwaitsThePerson);
        // A plan that appears for the first time opens the curtain on its own, so it is never missed. Only once: the
        // person opens and closes it after that, and nothing about the plan ever forces the agent to make one. Never while a
        // question is waiting for an answer: opening a sheet at the moment the app asks something is how the first press on the
        // card was spent closing it instead of answering.
        if (!_curtainOpened && Workspace.PendingApprovals.Count == 0 && _planBar is { IsVisible: true } bar && !bar.IsExpanded) { _curtainOpened = true; bar.Toggle("auto"); }
        _stats?.Sync();
        _homeWork?.RefreshClock();
        // The stop window can expire with no event of any kind, so the clock is what turns it into words and a choice.
        if (_stopUnconfirmed != Workspace.StopUnconfirmed)
        {
            _stopUnconfirmed = Workspace.StopUnconfirmed;
            RefreshActions();
            RefreshLiveSoon();
        }
    }

    /// <summary>
    /// Puts a pending question's answers back in view. The card is the thing that needs answering, and anything that moves the page - a plan
    /// list opening, the roster growing, a long summary - must not leave its buttons below the composer with only a hint saying so.
    /// </summary>
    private void BringAnswersIntoView()
    {
        if (_approvalCards.Children.Count == 0) return;
        var card = _approvalCards.Children[^1];
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (card.Parent is null) return;
            var answers = card.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == "Allow once");
            void Show()
            {
                var target = answers as Control ?? card;
                target.BringIntoView();
                // A card taller than the panel only reaches its full height once it has been laid out, so the first request can be
                // measured against the shorter extent from before this pass and land nowhere. Ask again after the pass, so the cue
                // shows the answers it named instead of promising something the layout could not reach.
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (target.IsAttachedToVisualTree()) target.BringIntoView();
                }, Avalonia.Threading.DispatcherPriority.Background);
            }
            // The person pressed the cue, so this move is theirs and the view keeps it. A card merely arriving does not move anyone.
            if (_conversationFollow is { } follow) follow.ShowRequested(Show); else Show();
            RefreshAnswerCue();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void RefreshLive()
    {
        using var perfTiming = PerfDiagnostics.Time("home.live");
        PerfDiagnostics.Mark("home.live");
        // Only this chat's approvals show here; a chat running in the background keeps its own until it is opened. A chat's turns are one
        // chat: an approval raised on a continuation carries that turn's id, and matching only the session on screen hid the card while the
        // run waited on it, which is how a person ends up with a question and no Allow or Deny.
        var open = new HashSet<string>(StringComparer.Ordinal) { Workspace.Session?.Id ?? "" };
        foreach (var turn in Workspace.Thread) open.Add(turn.Id);
        var approvals = Workspace.PendingApprovals.Where(item => open.Contains(item.SessionId)).ToList();
        var approvalKey = string.Join(",", approvals.Select(item => item.Id));
        if (_approvalCardKey != approvalKey)
        {
            _approvalCardKey = approvalKey;
            _approvalCards.Children.Clear();
            // Routine items can share one checklist. Anything else is approved on its own card.
            var routine = approvals.Where(item => item.Request.Routine).ToList();
            if (routine.Count > 1)
            {
                var checklist = PermissionsView.Checklist(Workspace, routine);
                checklist.Tag = string.Join(",", routine.Select(item => item.Id));
                _approvalCards.Children.Add(checklist);
            }
            foreach (var approval in approvals.Where(item => routine.Count <= 1 || !item.Request.Routine))
            {
                var card = PermissionsView.Prompt(Workspace, approval);
                // The card carries the approval it answers, so the container can be compared with the queue instead of assumed to match it.
                card.Tag = approval.Id;
                _approvalCards.Children.Add(card);
            }
            ReportApprovalCards(approvals.Select(item => item.Id).ToList());
            // A card that needs an answer is scrolled into view with its buttons. The tester's follow-up card was taller than the space above the composer,
            // so its risk line and the whole action row sat below the fold, the panel did not move, and nothing said there was more: the card ended on a
            // sentence and a person read that as the app being stuck.
            if (_approvalCards.Children.Count > 0)
            {
                // A question arriving closes the plan list: the list is the person's to open, and a list that opens under a card pushes the
                // card's answers towards the composer. The card is the thing that needs answering, so it keeps the room. The view itself
                // does not move: a person who scrolled up to read keeps their place, and the cue below says something is waiting.
                if (_planBar is { IsExpanded: true } planBar) planBar.Close("card");
            }
        }
        // Each of these depends on something the event stream rarely changes, so each keeps its own cheap key and is
        // skipped when that key is unchanged. A fast stream then costs the live view only.
        var rosterKey = RosterKey(Workspace.Session, Workspace.ChatAgents?.Count ?? 0, Workspace.Settings.AgentOptions.Count);
        if (_rosterKey != rosterKey) { _rosterKey = rosterKey; RefreshAgentRoster(); }
        // The plan's key says what the list shows; the session's status is what the bar has to react to. A run that ends with every step
        // already done changes nothing in the key, and the one-second clock that would otherwise refresh the bar is stopped by that same
        // ending, so the status is compared here in its own right: a run that reached a terminal state is shown as one, list closed,
        // whether or not anything else about the plan moved.
        var planKey = PlanKey(Workspace.Session);
        var planStatus = Workspace.Session?.Status;
        if (_planKey != planKey || _planStatus != planStatus)
        {
            _planKey = planKey;
            _planStatus = planStatus;
            _planBar?.Refresh(Workspace.Session, Workspace.IsRunning, Workspace.OpenChatAwaitsThePerson);
        }
        _liveHeader?.Sync();
        if (Workspace.Session is null)
        {
            // Home answers "is anything running, and what" on its own. With no conversation open the live block used to disappear, so an idle
            // app and a broken one looked the same, and the separate Live work page was the only place that answered the question. This is that
            // answer and nothing more: the detailed view stays with the conversation, and Activity keeps the history.
            // One line, and only one state to describe: Workspace sets Engine and Session together (Workspace.cs:1561-1564), so a running
            // request always has a session and this branch is the idle case. There is nothing here to open, so the line does not pretend to.
            _live.Content = Kit.Text("Nothing is running. Start a request and its progress appears here.", "small");
            _live.IsVisible = true;
            return;
        }
        if (_homeWork is null)
        {
            _homeWork = new HomeLiveView(Window, () => _conversationFollow?.ContentChanged());
            // The header belongs to the same view: simple means state only.
            _liveHeader?.SetSimple(!_homeWork.DetailsOpen);
            _homeWork.DisclosureChanged += (_, open) => _liveHeader?.SetSimple(!open);
        }
        _homeWork.StopUnconfirmed = Workspace.StopUnconfirmed;
        _homeWork.Refresh();
        _live.Content = ActivityHost(Workspace.Session);
        _live.IsVisible = true;
    }
    public static (string Text, Tone Tone) TaskLook(TaskState state) => state switch
    {
        TaskState.Done => ("Finished", Tone.Success),
        TaskState.Running or TaskState.Starting => ("Working", Tone.Accent),
        TaskState.Verifying => ("Checking", Tone.Info),
        TaskState.Queued => ("Not started", Tone.Neutral),
        TaskState.Waiting => ("Waiting", Tone.Warning),
        TaskState.Blocked => ("Blocked", Tone.Warning),
        TaskState.RepairRequired => ("Needs repair", Tone.Warning),
        TaskState.Skipped => ("Skipped", Tone.Neutral),
        TaskState.Cancelled => ("Cancelled", Tone.Neutral),
        _ => ("Failed", Tone.Danger),
    };


    /// <summary>
    /// The finished request: an answer reads like a chat reply; finished work adds a
    /// compact change summary; a failure says what failed and offers fixes that match it.
    /// Technical detail (task results, usage) stays folded.
    /// </summary>
    private string? _resultKey;
    /// <summary>
    /// One line, written only when the cards on screen disagree with the queue: a pending approval for this chat with no card, or a card for an
    /// approval that is no longer pending. `approval_shown` is written where a card is built and cannot show a card that was later dropped or one that
    /// was never built, so this is the line that makes a card a person cannot answer visible in the log of the machine where it happens.
    /// </summary>
    private void ReportApprovalCards(List<string> selected)
    {
        var drawn = _approvalCards.Children.Select(child => child.Tag as string ?? "")
            .SelectMany(ids => ids.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var everything = Workspace.PendingApprovals.Select(item => item.Id).ToList();
        if (!ApprovalCardsDisagree(selected, drawn)) return;
        Workspace.Core.Log.Write("approval_cards_mismatch", new
        {
            session = Workspace.Session?.Id ?? "",
            thread = string.Join(",", Workspace.Thread.Select(turn => turn.Id)),
            pending_all = string.Join(",", everything),
            pending_this_chat = string.Join(",", selected),
            cards = string.Join(",", drawn),
            running = Workspace.IsRunning,
            status = Workspace.Session?.Status.ToString() ?? "",
        });
    }

    /// <summary>
    /// Whether the cards on screen disagree with the approvals this chat is waiting on, in either direction: a pending approval with no card, or a card
    /// for an approval that is no longer pending. Order is not a disagreement; a missing or extra id is.
    /// </summary>
    internal static bool ApprovalCardsDisagree(IEnumerable<string> pending, IEnumerable<string> drawn) =>
        !pending.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(drawn.OrderBy(id => id, StringComparer.Ordinal), StringComparer.Ordinal);

    private void RefreshResult()
    {
        using var perfTiming = PerfDiagnostics.Time("home.result");
        PerfDiagnostics.Mark("home.result");
        if (Workspace.IsRunning || Workspace.Session is not { Outcome: { } outcome } session) { _result.Content = null; _resultKey = null; return; }
        var key = $"{session.Id}|{session.Status}|{session.EventSequence}|{session.Runs.Count}|{session.Artifacts.Count}|{outcome.Headline}|{outcome.Reason}|{outcome.Verification}|{session.PersistenceWarning}|{session.ResultAcceptedAt}";
        if (_resultKey == key) return;
        _resultKey = key;
        if (session.Status == SessionStatus.ExecutionReview)
        {
            // The one card a stuck person sees was the one card with no way out: this branch drew its own buttons and never
            // reached Recovery(). The clear action leads here, and the dead end to AI Team is gone: OpenCode is the only agent
            // present and it cannot enforce read-only, so that button sent people to a page that could not answer it.
            var blocked = session.RecoveryCheckpoints.Any(item => item.BlocksWrites || item.WriteInspectionRequired);
            // One chat, one account of what happened. The card echoed the reason saved with the chat, so a chat saved before a wording fix
            // showed the old instruction at the top and the new sentence below it. The card states the condition now, and the saved words
            // stay as evidence behind a disclosure.
            var banner = blocked
                ? "This chat recorded changes that were never checked, so its next message is saved instead of run."
                : "This message was saved and never ran. Nothing is running now.";
            _result.Content = Kit.Column(8, Wrapped(banner, "small"),
                blocked ? Kit.Text("This chat only. Other chats in this project can still run.", "caption", "Text3Brush") : null,
                // The program already has the request, so clearing offers to run it: asking someone to send the same message again is the wrong
                // end of the loop.
                Kit.Wrap(blocked ? Kit.Button("I checked the files · clear and run", () =>
                {
                    Workspace.ClearRecoveryBlocks(session);
                    _ = Workspace.StartAsync(session.Request, continueFrom: session);
                }, "primary", Icons.Check) : null,
                    Kit.Button("Inspect changes", () => Window.ShowSurface(WorkspaceSurface.Changes), "subtle")),
                Disclosure("Recorded file evidence", Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(string.Join('\n',
                    session.RecoveryCheckpoints.SelectMany(checkpoint => checkpoint.FileObservations).Take(20))), "small")),
                outcome.Reason.Length > 0 && !string.Equals(outcome.Reason, banner, StringComparison.Ordinal)
                    ? Disclosure("What this chat saved at the time", Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(outcome.Reason), "small"))
                    : null);
            return;
        }
        // The same rule the engine builds its options from, so a state that offers a next step in the terminal offers one here too.
        var failed = SessionStatusText.NeedsNextStep(session.Status);
        if (session.Mode != "build" && !failed)
        {
            _result.Content = Answer(session, outcome);
            return;
        }
        var (text, tone, icon) = StatusLook(session.Status, outcome.ProductionReady, outcome.ReviewStatus, session.EndedByDenial);
        var headlineText = Kit.Selectable(session.EndedByDenial ? RunOutcomeWords.DeclinedHeadline : outcome.Headline, "title");
        headlineText.TextWrapping = TextWrapping.Wrap;
        var hasOutputs = session.Artifacts.Any(item => item.Kind == ArtifactKind.File && File.Exists(item.Path));
        var body = Kit.Column(12,
            headlineText,
            // On a declined run the headline above already says the person declined and what was refused. The badge row does not draw the state word a
            // second time on the same card; the run header keeps it, which is where a run's state belongs.
            Kit.Wrap(session.EndedByDenial ? null : Kit.Badge(text, tone, icon, selectable: true),
                hasOutputs && !outcome.ProductionReady ? Kit.Badge("Saved files", Tone.Info, selectable: true) : null,
                outcome.ReviewStatus.Length > 0 && session.Status != SessionStatus.OutputReadyReviewIncomplete ? Kit.Badge(outcome.ReviewStatus, Tone.Info, selectable: true) : null,
                // A review that did not run because of a setting is worth a way to change that setting (finding 234).
                // A way in, not a nag: the link goes to the row itself and nothing is turned on for them.
                ReviewSettingLink(outcome.ReviewStatus)),
            Who(session, outcome),
            BuildExecutionSummary(session),
            ChangesTable(session),
            DeliverableActions(session),
            PersistenceWarning(session),
            PartialResponse(session),
            failed ? Recovery(session, outcome) : outcome.Reason.Length > 0 ? Kit.Column(10,
                outcome.Reason.TrimStart().StartsWith('#') ? null : Kit.Selectable("Summary", "subtitle"), ConversationMarkdown(outcome.Reason, session)) : null,
            null);
        // Cost telemetry, not a result: tokens and throughput sit behind the disclosure with the verification. A person who asked for a one-line
        // text file should not be reading "195.8/s average", and that number means nothing outside this codebase.
        var usage = HomeLiveProjection.Build(session, Workspace.IsRunning).Usage;
        var details = Kit.Column(10,
            outcome.ReviewDetail.Length > 0 ? Kit.Selectable(outcome.ReviewDetail, "small") : null,
            outcome.Verification.Length > 0 ? Wrapped(outcome.Verification, "small") : null,
            usage.TokensText.Length > 0
                ? Kit.Selectable(usage.TokensText + " tokens" + (usage.RateText.Length > 0 ? " · " + usage.RateText + " tokens per second" : ""), "small")
                : null);
        foreach (var line in outcome.WhatHappened) details.Children.Add(Wrapped("• " + line, "small"));
        foreach (var line in outcome.Results.Take(12)) details.Children.Add(Kit.Selectable(line, "small"));
        body.Children.Add(Disclosure("Verification and changes", details));
        body.Children.Add(Kit.Row(2,
            Kit.IconButton(Icons.Copy, "Copy result", () => _ = Window.CopyAsync(outcome.Headline + "\n\n" + outcome.Reason + "\n\n" + string.Join("\n", outcome.Results))),
            session.ResultAcceptedAt.HasValue ? Kit.Selectable("Accepted", "small") :
                session.Mode == "build" && (outcome.Done > 0 || session.Artifacts.Any(artifact => artifact.Kind == ArtifactKind.File))
                    ? Kit.Button("Accept result", () =>
                    {
                        session.ResultAcceptedAt = DateTimeOffset.UtcNow;
                        Workspace.Core.Sessions.Save(session);
                        RefreshResult();
                    }, "subtle") : null,
            session.Mode == "build" ? Kit.Button("Request revision", () =>
            {
                ContinueFrom(session);
                // Only the person's own words go in the box. The guidance is the grey placeholder, which cannot be sent, so pressing send without
                // typing cannot make T-Rex's instruction look like the person's request.
                _composer.Text = "";
                _composer.PlaceholderText = Trex.Core.Sessions.RevisionRequest.Hint;
                _composer.CaretIndex = 0;
                _composer.Focus();
            }, "subtle") : null,
            failed ? null : Kit.IconButton(Icons.Refresh, "Run again", () => _ = Workspace.StartAsync(session.Request)),
            session.SnapshotRef.Length > 0 && session.Changes.Count > 0 ? Kit.Button("Undo", () => _ = Window.Page<SessionsPage>("sessions").UndoAsync(session), "subtle", Icons.Undo) : null));
        _result.Content = body;
    }

    /// <summary>A quiet folded section with the standard arrow at the far right.</summary>
    private static Control Disclosure(string title, Control content) => Ui.Disclosure.Create(title, content);

    private static TextBlock Wrapped(string text, string classes)
    {
        var block = Kit.Selectable(text, classes);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    /// <summary>Who answered, how, how long and how many tokens, on one quiet line.</summary>
    private Control Who(Session session, Outcome outcome)
    {
        var name = HomeLiveProjection.Respondent(session);
        var switched = Workspace.Session?.Id == session.Id && Workspace.Timeline.Any(entry => entry.Kind == TimelineKind.Fallback);
        var meta = string.Join(" · ", new[]
        {
            session.Mode is "chat" or "build" ? "" : ConversationList.ModeName(session.Mode),
            outcome.Seconds > 0 ? TaskContributionProjection.Precise(outcome.Seconds) : "",
            switched ? "switched agent automatically" : "",
        }.Where(part => part.Length > 0));
        var row = Kit.Row(8, Kit.Avatar(name, 20), Kit.Text(name, "small"), Kit.Text(meta, "caption"));
        if (switched) ToolTip.SetTip(row, "The first agent could not answer, so another ready agent did. See recent activity in Home or open full activity.");
        return row;
    }

    // ------------------------------------------------------------ chat view

    private readonly Dictionary<string, (Session Session, Control View)> _threadViews = new(StringComparer.Ordinal);
    private (string Id, string Request, string Attachments, bool Running)? _userBubbleKey;

    /// <summary>Retain complete earlier answers and their native text selections across unrelated activity refreshes.</summary>
    private void RefreshThread()
    {
        var turns = Workspace.Thread;
        var ids = turns.Select(turn => turn.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _threadViews.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            _thread.Children.Remove(_threadViews[id].View);
            _threadViews.Remove(id);
        }
        for (var index = 0; index < turns.Count; index++)
        {
            var session = turns[index];
            if (!_threadViews.TryGetValue(session.Id, out var entry) || !ReferenceEquals(entry.Session, session))
            {
                if (entry.View is not null) _thread.Children.Remove(entry.View);
                entry = (session, BuildHistoricalTurn(session));
                _threadViews[session.Id] = entry;
            }
            if (_thread.Children.IndexOf(entry.View) == index) continue;
            _thread.Children.Remove(entry.View);
            _thread.Children.Insert(index, entry.View);
        }
        _thread.IsVisible = turns.Count > 0;
    }

    private Control BuildHistoricalTurn(Session session)
    {
        var outcome = session.Outcome;
        var answer = outcome is null ? SessionStatusText.Label(session.Status) : string.IsNullOrWhiteSpace(outcome.Reason) ? outcome.Headline : outcome.Reason;
        if (session.EndedByDenial) answer = RunOutcomeWords.DeclinedHeadline + "\n\n" + answer;
        var respondent = HomeLiveProjection.Respondent(session);
        Control text = ConversationMarkdown(answer, session);
        if (answer.Length > 8000) text = new Expander { Header = $"Read full answer · {answer.Length:N0} characters", Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
        var (label, tone, icon) = StatusLook(session.Status, outcome?.ProductionReady == true, outcome?.ReviewStatus ?? "", session.EndedByDenial);
        var header = Kit.Row(8, Kit.Avatar(respondent, 20), Kit.Selectable(respondent, "small"), Kit.Badge(label, tone, icon),
            Kit.IconButton(Icons.Copy, "Copy answer", () => _ = Window.CopyAsync(answer)));
        return Kit.Column(16, Bubble(session.Request, ConversationAttachments(session.InputAttachments), session),
            Kit.Column(10, header, text, PartialResponse(session), DeliverableActions(session), PersistenceWarning(session), BuildExecutionSummary(session)));
    }

    /// <summary>Whether the review outcome is one the person's own setting caused, so the setting is worth reaching.</summary>
    internal static bool ShowsReviewSetting(string reviewStatus) => reviewStatus is "Review Skipped";

    private Control? ReviewSettingLink(string reviewStatus) => ShowsReviewSetting(reviewStatus)
        ? Kit.Button("Change in Settings", () =>
        {
            Window.Navigate("settings");
            Window.Page<SettingsPage>("settings").ShowSection("recovery");
        }, "link", Icons.Chevron)
        : null;

    // The answer is rendered where the person reads it, at the top of the live view. This block is only for a run that did
    // not finish, where the text that did arrive has to be labelled as incomplete rather than passed off as an answer.
    private Control? PartialResponse(Session session) => string.IsNullOrWhiteSpace(session.PartialResponse)
        || SessionStatusText.IsSuccessful(session.Status)
        ? null : Kit.Column(6, Wrapped("Incomplete provider response", "caption"), ConversationMarkdown(session.PartialResponse, session));

    private Border Bubble(string message, Control? extra, Session? turn = null)
    {
        var text = Kit.Selectable(message, "body");
        text.TextWrapping = TextWrapping.Wrap;
        var bubble = new Border { Child = Kit.Column(4, text, extra, Kit.Row(2, Kit.IconButton(Icons.Copy, "Copy your message", () => _ = Window.CopyAsync(message)), turn is null ? null : RewindActions(turn))), Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 680 };
        bubble.Res(Border.BackgroundProperty, "AccentSoftBrush");
        AutomationProperties.SetName(bubble, "Your message");
        return bubble;
    }

    private void RefreshUserBubble()
    {
        if (Workspace.Session is not { } session) { _userBubble.Content = null; _userBubbleKey = null; return; }
        var key = (session.Id, session.Request, string.Join("|", Workspace.LastAttachments.Select(item => item.Path)), Workspace.IsRunning);
        if (_userBubbleKey == key) return;
        _userBubbleKey = key;
        _userBubble.Content = Bubble(session.Request, ConversationAttachments(Workspace.LastAttachments), Workspace.IsRunning ? null : session);
    }

    private Control? ConversationAttachments(IReadOnlyList<Attachment> items)
    {
        if (items.Count == 0) return null;
        var attachments = new WrapPanel();
        foreach (var item in items.Take(20))
        {
            attachments.Children.Add(new AttachmentPreviewCard(Workspace.Core, item, () => Window.WorkspacePanel.Open(item.Path)));
        }
        return attachments;
    }


    /// <summary>
    /// No conversation yet: a short greeting and a few starting points. A Team adds
    /// its own examples; setting it up stays one quiet link.
    /// </summary>
    private void RefreshWelcome()
    {
        using var perfTiming = PerfDiagnostics.Time("home.welcome");
        if (Workspace.Session is not null || Workspace.Thread.Count > 0) { _welcome.Content = null; _welcome.IsVisible = false; return; }
        var active = Trex.Core.Teams.DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        var examples = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var prompts = active?.TypicalTasks.Take(3).ToList() ?? ["What can T-Rex do?", "Explain how OAuth works", "Review the project I open", "Build a landing page"];
        foreach (var prompt in prompts)
        {
            var captured = prompt;
            var example = Kit.Button(prompt, () => SetRequest(captured), "chip");
            example.Margin = new Thickness(3);
            examples.Children.Add(example);
        }
        Control? setup = null;
        if (active is not null)
        {
            var checks = Workspace.Core.Teams.Check(active, resolveProduction: tool => Workspace.ToolAccess(tool, active));
            var (ready, total, missing) = Trex.Core.Teams.JobTeamService.Progress(checks);
            if (missing > 0)
            {
                var link = Kit.Button($"Check {active.Name} access · {Trex.Core.Teams.CapabilityReadinessService.Label(Trex.Core.Teams.CapabilityReadinessService.Aggregate(checks))}", () => { Window.Navigate("teams"); Window.Page<TeamsPage>("teams").OpenSetup(active.Id); }, "link");
                link.HorizontalAlignment = HorizontalAlignment.Center;
                setup = link;
            }
        }
        var project = Workspace.Project;
        var readyAgents = Workspace.Settings.EnabledAgents.Where(id => Workspace.Readiness(id) == Trex.Core.Agents.AgentReadiness.InstalledReady)
            .Select(id => Workspace.Core.Registry.Get(id)?.Name).OfType<string>().ToArray();
        var context = Kit.Column(8,
            Kit.Text(project is null ? "Choose a project, or start a chat" : "Working in " + project.Name, "subtitle"),
            Kit.Wrap(Kit.Button(project is null ? "Open project folder..." : "Projects", () => { if (project is null) _ = Window.PickProjectAsync(); else Window.Navigate("projects"); }, "subtle", Icons.Folder),
                Kit.Button(readyAgents.Length == 0 ? "Connect AI" : "AI · " + string.Join(", ", readyAgents.Take(2)), () => Window.Navigate("agents"), "subtle", Icons.Agent),
                Kit.Button("Tools", () => Window.Navigate("connections"), "subtle", Icons.Plug)));
        var column = Kit.Column(12, context, examples, setup);
        column.Margin = new Thickness(0, 12, 0, 0);
        column.HorizontalAlignment = HorizontalAlignment.Stretch;
        _welcome.Content = column;
        _welcome.IsVisible = true;
    }

    /// <summary>
    /// Finding 237: the app recorded which chat was working when it stopped and told nobody. A crash that leaves
    /// half-written files and says nothing is the failure a person cannot forgive, so the chat is named on the screen
    /// it lands on, with what happened to its files and one way to open it.
    /// </summary>
    internal static bool ShowInterruptedNotice(string unfinishedSession, string? currentSession) =>
        unfinishedSession.Length > 0 && unfinishedSession != currentSession;

    internal const string InterruptedNoticeText = "This chat was interrupted while working. Files it had written are kept.";

    private void RefreshInterrupted()
    {
        if (!ShowInterruptedNotice(Workspace.UnfinishedSessionId, Workspace.Session?.Id)
            || Workspace.Core.Sessions.Load(Workspace.UnfinishedSessionId) is not { } interrupted)
        {
            _interrupted.Content = null;
            return;
        }
        var open = Kit.Button("Open that chat", () =>
        {
            Workspace.ShowSession(interrupted);
            Workspace.ClearUnfinishedSession();
            Window.Navigate("home");
            Refresh();
        }, "subtle", Icons.Chevron);
        AutomationProperties.SetName(open, "Open the chat that was interrupted");
        _interrupted.Content = Kit.Column(6, Kit.Text(InterruptedNoticeText, "small"), Kit.Row(8, open));
    }


    /// <summary>The skills chip: shown only when the message will use skills or the user chose some.</summary>
    private void RefreshSkillChips()
    {
        using var perfTiming = PerfDiagnostics.Time("home.skills");
        var skills = Workspace.EffectiveSkills();
        var chosen = Workspace.SkillOverrides.Count > 0;
        _skillsButton.IsVisible = true;
        _skillsButton.Content = Kit.Row(4, Kit.Icon(Icons.Skills, 13), Kit.Text(skills.Count == 0 ? "Skills" : $"Skills · {skills.Count}", "small"), Kit.Icon(Icons.ChevronDown, 11, "Text3Brush"));
        ToolTip.SetTip(_skillsButton, skills.Count == 0 ? "No skills for this message (you removed them)" : (chosen ? "Your choice: " : "Suggested for this message: ") + string.Join(", ", skills.Select(skill => skill.Manifest.Name)));
        RefreshSkillTokens();
    }

    private readonly List<Control> _skillTokens = [];

    /// <summary>One removable token per skill the user picked (slash menu or picker), next to the attachment cards, like a file.</summary>
    private void RefreshSkillTokens()
    {
        foreach (var old in _skillTokens) _chips.Children.Remove(old);
        _skillTokens.Clear();
        var installed = Workspace.Core.Skills.Installed();
        // A skill the user turned off is not used even when an override adds it, so it gets no token.
        foreach (var (id, on) in Workspace.SkillOverrides.Where(pair => pair.Value).ToArray())
        {
            if (installed.FirstOrDefault(skill => string.Equals(skill.Id, id, StringComparison.OrdinalIgnoreCase)) is { } found && (!found.Enabled || found.DisabledReason.Length > 0)) continue;
            var name = installed.FirstOrDefault(skill => string.Equals(skill.Id, id, StringComparison.OrdinalIgnoreCase))?.Manifest.Name ?? id;
            var captured = id;
            var close = Kit.IconButton(Icons.Close, "Remove skill " + name, () => Workspace.SetSkillOverride(captured, null));
            var token = new Border
            {
                Child = Kit.Row(6, Kit.Icon(Icons.Skills, 13), Kit.Text(SlashCommands.SkillCommand(name), "small"), close),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 2, 2), Margin = new Thickness(0, 0, 6, 6),
            };
            token.Res(Border.BackgroundProperty, "Surface2Brush");
            AutomationProperties.SetName(token, "Skill " + name);
            _skillTokens.Add(token); _chips.Children.Insert(0, token);
        }
        _chips.IsVisible = _chips.Children.Count > 0;
    }

    private bool _tipsPending;

    private void RefreshTipsSoon()
    {
        if (_tipsPending) return;
        _tipsPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _tipsPending = false; RefreshTips(); }, TimeSpan.FromMilliseconds(500));
    }

    /// <summary>Optional next steps (never more than two; a dismissed tip does not come back).</summary>
    private HashSet<string> TimedSkills() { using var t = PerfDiagnostics.Time("home.tips.skills"); return Workspace.EffectiveSkills().Select(skill => skill.Id).ToHashSet(); }

    private void RefreshTips()
    {
        using var perfTiming = PerfDiagnostics.Time("home.tips");
        _tips.Children.Clear();
        if (Workspace.IsRunning) { _tips.IsVisible = false; return; }
        var team = Trex.Core.Teams.DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project)?.Id ?? "";
        var context = new Trex.Core.Connections.TipContext
        {
            Request = "",
            Attachments = Workspace.PendingAttachments.Select(path => AttachmentService.Classify(path)).ToList(),
            TeamId = team.Length > 0 ? team : null,
            ActiveSkills = TimedSkills(),
            InstalledSkills = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet(),
            TeamConnections = Trex.Core.Teams.DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project) is { } activeTeam
                ? TeamConnections(activeTeam) : [],
            Dismissed = Workspace.Settings.DismissedTips,
        };
        foreach (var tip in Trex.Core.Connections.Recommendations.For(context))
        {
            var captured = tip;
            var text = Kit.Text(tip.Text, "small");
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalAlignment = VerticalAlignment.Center;
            // Text takes the free width and wraps; the buttons keep their size.
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
            var icon = Kit.Icon(Icons.Info, 14, "InfoBrush");
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var apply = Kit.Button(tip.ButtonLabel, () => _ = ApplyTipAsync(captured), "link");
            Grid.SetColumn(apply, 2);
            row.Children.Add(apply);
            var dismiss = Kit.IconButton(Icons.Close, "Don't suggest this again", () => { Workspace.Settings.DismissedTips.Add(captured.Id); Workspace.SaveSettings(); RefreshTips(); });
            Grid.SetColumn(dismiss, 3);
            row.Children.Add(dismiss);
            var chip = new Border { Child = row, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 2, 2, 2), Margin = new Thickness(0, 0, 0, 6) };
            chip.Res(Border.BackgroundProperty, "InfoSoftBrush");
            _tips.Children.Add(chip);
        }
        _tips.IsVisible = _tips.Children.Count > 0;
    }

    private async Task ApplyTipAsync(Trex.Core.Connections.Tip tip)
    {
        switch (tip.Action)
        {
            case Trex.Core.Connections.TipAction.AddSkill:
                var ids = tip.Argument.Split(',');
                var installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet();
                foreach (var id in ids.Where(id => !installed.Contains(id))) await Window.Page<SkillsPage>("skills").InstallByIdAsync(id);
                installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet();
                foreach (var id in ids.Where(installed.Contains)) Workspace.SetSkillOverride(id, true);
                break;
            case Trex.Core.Connections.TipAction.Connect:
                if (Workspace.Connections().FirstOrDefault(item => item.Id == tip.Argument) is { } item && item.Actions.FirstOrDefault() is { } action)
                    await ConnectionUi.RunAsync(item, action);
                break;
        }
        RefreshTips();
    }

    /// <summary>A chat-style answer: who answered, the text, and small actions.</summary>
    private Control Answer(Session session, Outcome outcome)
    {
        var actions = Kit.Row(2,
            Kit.IconButton(Icons.Copy, "Copy", () => _ = Window.CopyAsync(outcome.Reason)),
            Kit.IconButton(Icons.Refresh, "Run again from here", () => _ = Workspace.StartAsync(session.Request, continueFrom: Workspace.Thread.LastOrDefault())),
            session.Mode == "plan" ? Kit.Button("Build this plan", () => _ = BuildPlanAsync(session), "primary", Icons.Tool, "The team carries out this plan") : null);
        var note = session.Mode is "chat" or "ask" ? null : Wrapped(outcome.Verification, "caption");
        var answer = string.IsNullOrWhiteSpace(outcome.Reason) ? outcome.Headline : outcome.Reason;
        // A refusal names itself first: the card used to give the plan's own sentence and no reason at all.
        if (session.EndedByDenial) answer = RunOutcomeWords.DeclinedHeadline + "\n\n" + answer;
        return Kit.Column(14, Who(session, outcome), PersistenceWarning(session), ConversationMarkdown(answer, session),
            DeliverableActions(session), note, BuildExecutionSummary(session), actions);
    }

    private Control? PersistenceWarning(Session session)
    {
        if (session.PersistenceWarning.Length == 0) return null;
        return Kit.Column(6, Kit.Selectable("Chat history could not be saved", "small", "WarningBrush"),
            Kit.Selectable("The current task evidence remains available in this window. Fix the storage problem before closing T-Rex.", "small"),
            Disclosure("Storage details", Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(session.PersistenceWarning), "small")),
            Kit.Button("Retry saving chat", () =>
            {
                var saved = Workspace.RetrySessionSave();
                Window.Toast(saved ? "Chat saved" : "Chat not saved", saved ? "Task history is saved." : "Storage is still unavailable. Keep this window open and inspect storage details.", saved ? ToastKind.Success : ToastKind.Error);
                _resultKey = null; RefreshResult();
            }, "subtle"));
    }

    private async Task BuildPlanAsync(Session plan)
    {
        if (Workspace.Project is null) return;
        var team = Workspace.Settings.ActiveTeam.Length > 0 ? Workspace.Settings.ActiveTeam : null;
        var steps = plan.Outcome?.Reason ?? "";
        await Workspace.StartAsync($"Build this plan for: {plan.Request}\n\n{(steps.Length > 6000 ? steps[..6000] : steps)}", team, continueFrom: plan, mode: Trex.Core.Orchestration.ChatMode.Build);
        Refresh();
    }

    /// <summary>What failed and what to do next, with buttons that match the kind of failure.</summary>
    private Control Recovery(Session session, Outcome outcome)
    {
        var why = outcome.PrimaryFailure.Length > 0 ? outcome.PrimaryFailure : "";
        var buttons = Kit.Wrap();
        var inspectionRequired = RequestEngine.RequiresWriteInspection(session);
        var providerBlocked = session.RecoveryCheckpoints.Any(checkpoint => checkpoint.Availability == nameof(AgentAvailabilityState.PermissionBlocked))
            || !inspectionRequired && session.RecoveryCheckpoints.Any(checkpoint => checkpoint.WriteInspectionRequired);
        var planningFailed = session.Mode == "build" && session.Tasks.Count == 0
            && session.Dispatches.Any(dispatch => dispatch.Purpose.StartsWith("planning", StringComparison.Ordinal));
        // The rule lives in the engine: a page that decides on its own whether continuing is safe is how the two sides drift apart.
        if (RequestEngine.CanContinue(session))
            buttons.Children.Add(Kit.Button("Continue unfinished work", () => _ = Workspace.StartAsync(session.Request,
                continueFrom: session, mode: ChatMode.Build, resumeInterrupted: true), "primary"));
        foreach (var option in outcome.Recovery.Take(4))
        {
            if (inspectionRequired && option.Kind is nameof(Trex.Core.Orchestration.RecoveryKind.Retry) or nameof(Trex.Core.Orchestration.RecoveryKind.TryAnotherAgent)) continue;
            if (providerBlocked && option.Kind is not (nameof(RecoveryKind.Retry) or nameof(RecoveryKind.TryAnotherAgent))) continue;
            var captured = option;
            var label = planningFailed && option.Kind == nameof(RecoveryKind.Retry) ? "Retry planning" : option.Label;
            var button = Kit.Button(label, () => _ = RecoverAsync(session, captured), buttons.Children.Count == 0 ? "primary" : "");
            ToolTip.SetTip(button, option.Detail);
            button.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(button);
        }
        if (planningFailed && !inspectionRequired && !providerBlocked)
            buttons.Children.Add(Kit.Button("Choose another model", () => _ = ModelPicker.ShowAsync(Window, Workspace,
                Workspace.Members().Select(member => member.Adapter).DistinctBy(adapter => adapter.Id).ToArray(), Workspace.Project), "subtle"));
        var checkpointEvidence = Kit.Column(6);
        foreach (var checkpoint in session.RecoveryCheckpoints.TakeLast(5))
        {
            checkpointEvidence.Children.Add(Kit.Text(checkpoint.FailedAgent + " · " + checkpoint.State, "small"));
            if (checkpoint.CompletedTasks.Count > 0) checkpointEvidence.Children.Add(Kit.Text("Completed work retained: " + string.Join(", ", checkpoint.CompletedTasks), "small"));
            if (checkpoint.FileObservations.Count > 0) checkpointEvidence.Children.Add(Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(string.Join('\n', checkpoint.FileObservations)), "mono"));
            else if (checkpoint.WriteInspectionRequired) checkpointEvidence.Children.Add(Kit.Text("Affected files are not fully known. Inspect the project and available diffs; missing observations are not proof of no changes.", "small"));
            if (checkpoint.NextAction.Length > 0) checkpointEvidence.Children.Add(Kit.Text(Trex.Core.Runtime.Redactor.Redact(checkpoint.NextAction), "small"));
        }
        checkpointEvidence.IsVisible = false;
        if (inspectionRequired || session.Changes.Count > 0) buttons.Children.Add(Kit.Button("Inspect changes", () =>
        {
            checkpointEvidence.IsVisible = true;
            Window.ShowSurface(WorkspaceSurface.Changes);
        }, "subtle", Icons.File));
        // The way out. Without it a chat that stopped before running stays stopped: the block it recorded is never cleared by anything
        // the person can press, and every new message is saved instead of run.
        if (inspectionRequired) buttons.Children.Add(Kit.Button("I checked the files · clear and run", () =>
        {
            Workspace.ClearRecoveryBlocks(session);
            _ = Workspace.StartAsync(session.Request, continueFrom: session);
        }, "subtle", Icons.Check));
        if (inspectionRequired) buttons.Children.Add(Kit.Button("Continue read-only", () =>
        {
            var draft = _composer.Text;
            Workspace.SetMode(Trex.Core.Orchestration.ChatMode.Ask);
            ContinueFrom(session);
            _composer.Text = !string.IsNullOrWhiteSpace(draft) ? draft : "Explain the retained failure evidence and current files. Identify completed work, uncertain changes and the next safe action. Do not change files or run commands.";
        }, "subtle", Icons.Send));
        // One way forward when a provider was refused a folder: allow that folder and run the same request again. The grant is the
        // folder the request is about, written where Settings shows it, so it can be taken back there.
        if (providerBlocked && Workspace.Project is { } blockedProject)
            buttons.Children.Add(Kit.Button("Allow and run again", () =>
            {
                if (!Workspace.Settings.Permissions.OutsideFolders.Contains(blockedProject.Path, StringComparer.OrdinalIgnoreCase))
                    Workspace.Settings.Permissions.OutsideFolders.Add(blockedProject.Path);
                Workspace.Settings.Permissions.ReadOutsideProject = true;
                Workspace.SaveSettings();
                Workspace.ClearRecoveryBlocks(session);
                _ = Workspace.StartAsync(session.Request, continueFrom: session, mode: ChatMode.Build);
            }, "primary", Icons.Check));
        if (providerBlocked && !inspectionRequired && !buttons.Children.OfType<Button>().Any())
            buttons.Children.Add(Kit.Button("Retry planning", () => _ = Workspace.StartAsync(session.Request, continueFrom: session), "primary"));
        var reasonText = ActivityProjection.IsProtocol(outcome.Reason) || outcome.Reason.Contains("\"jsonrpc\"", StringComparison.Ordinal)
                ? "The provider stopped. Technical details contain the recorded diagnostics." : Trex.Core.Runtime.Redactor.Redact(outcome.Reason);
        var reason = reasonText.Length > 0 ? Markdown.View(reasonText) : null;
        var whyText = why.Length > 0 && why != outcome.Reason ? Kit.Selectable(why, "small") : null;
        if (whyText is not null) whyText.TextWrapping = TextWrapping.Wrap;
        var diagnostics = Kit.Column(6, whyText);
        foreach (var run in session.Runs.Where(item => item.Diagnostics.Length > 0).TakeLast(3))
            diagnostics.Children.Add(Kit.Selectable(Trex.Core.Runtime.Redactor.Redact(run.Diagnostics), "mono"));
        diagnostics.Children.Add(Kit.Button("Copy diagnostics", () =>
        {
            var report = string.Join("\n\n", session.Runs.TakeLast(6).Select(run =>
                $"{run.Agent} · {run.Purpose} · {run.Outcome}\nProcess: {run.ProcessOutcome ?? "unrecorded"} · Exit: {run.ExitCode?.ToString() ?? "unrecorded"}\n"
                + $"Host termination: {run.HostTermination ?? "unrecorded"} · Incomplete streams: {run.StreamsIncomplete}\n"
                + $"{run.ProviderFailureCode} · {run.FailureStage}\n{run.CommandLine}\n{run.Reason}\n{run.Diagnostics}"));
            _ = Window.CopyAsync(Trex.Core.Runtime.Redactor.Redact(outcome.Reason + "\n\n" + report));
        }, "link"));
        diagnostics.Children.Add(Kit.Button("Open problems", () => Window.ShowSurface(WorkspaceSurface.Problems), "link"));
        return Kit.Column(8, reason,
            inspectionRequired ? Kit.Text("Some files may have changed, so this needs a look before another AI carries on. T-Rex will not re-run anything by itself, and looking does not allow a retry.", "small", "WarningBrush") : null,
            buttons, Disclosure("Technical details", diagnostics), checkpointEvidence);
    }

    private async Task RecoverAsync(Session session, RecoveryOption option)
    {
        if (!Enum.TryParse<Trex.Core.Orchestration.RecoveryKind>(option.Kind, out var kind)) return;
        switch (kind)
        {
            case Trex.Core.Orchestration.RecoveryKind.Retry:
            case Trex.Core.Orchestration.RecoveryKind.Regenerate:
                await Workspace.StartAsync(session.Request, continueFrom: session);
                break;
            case Trex.Core.Orchestration.RecoveryKind.TryAnotherAgent:
                await RetryWithAsync(session);
                break;
            case Trex.Core.Orchestration.RecoveryKind.OpenAgents:
                Window.Navigate("agents");
                break;
            case Trex.Core.Orchestration.RecoveryKind.OpenProductionTools:
                Window.Page<ConnectionsPage>("connections").ShowProductionTool(option.Argument);
                break;
            default:
                if (await Workspace.FixAsync(kind, option.Argument))
                {
                    Window.Toast(option.Label, "Done. Retrying the request.", ToastKind.Success);
                    await Workspace.StartAsync(session.Request, continueFrom: session);
                }
                break;
        }
        Refresh();
    }

    /// <summary>"15k in · 397 out" for the meta line, or "" when no agent reported usage.</summary>
    private static string UsageSummary(Session session)
    {
        var snapshot = UsageLedger.Contributions(session);
        Trex.Core.Agents.UsageReport? total = null;
        foreach (var row in snapshot.Models) total = Trex.Core.Agents.UsageReport.Combine(total, row.Usage);
        if (total is null) return snapshot.Models.Count > 0 ? "Usage not reported" : "";
        var partial = snapshot.OmittedRuns > 0 || snapshot.Models.Any(row => row.Coverage != "Provider report");
        return (partial ? "Partial reported usage · " : "Reported usage · ")
            + (total.InputTokens is { } input ? UsageHistory.Tokens(input) + " in" : "Input not reported") + " · "
            + (total.OutputTokens is { } output ? UsageHistory.Tokens(output) + " out" : "Output not reported")
            + (total.CostUsd is { } cost ? $" · ${cost:0.####} reported cost" : "");
    }

    /// <summary>Tokens per agent as the agents reported them (inside Details).</summary>
    private Control UsageDetail(Session session)
        => UsageContributionView.Build(UsageLedger.Contributions(session), "Model usage");

    private void ContinueFrom(Session session)
    {
        _composer.PlaceholderText = $"Follow-up to \"{session.Title}\"...";
        _composer.Text = "";
        _composer.Focus();
        _continue = session;
        RefreshActions();
    }

    private Session? _continue;

    private async Task RetryWithAsync(Session session)
    {
        var members = Workspace.Core.BuildMembers(Workspace.Project, agentIds: Workspace.Core.Registry.Adapters.Select(adapter => adapter.Id).ToList());
        var boxes = members.Select(member => new CheckBox { Content = member.Name, Tag = member.Id, IsChecked = !session.Agents.Contains(member.Name) }).ToList();
        var result = await Window.Dialogs.ShowAsync("Retry with different agents", Kit.Column(8, [Kit.Text("Choose the agents for this retry.", "small"), .. boxes]), ["Retry", "Cancel"]);
        var chosen = boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
        if (result == 0 && chosen.Count > 0 && !RequestEngine.RequiresWriteInspection(session))
            await Workspace.StartAsync(session.Request, agentIds: chosen, continueFrom: session);
    }

    private async Task ShowDiffAsync(Session session, string path)
    {
        var diff = await Workspace.Core.Git.DiffAsync(session.Project, path, session.SnapshotRef.Length > 0 ? session.SnapshotRef : null);
        if (diff.Length == 0) diff = "No Git diff is available for this file (the project may not use Git).";
        var lines = new StackPanel();
        foreach (var line in diff.Split('\n').Take(1500))
        {
            var block = Kit.Selectable(line, "mono");
            var border = new Border { Child = block, Padding = new Thickness(6, 0) };
            if (line.StartsWith('+') && !line.StartsWith("+++")) border.Res(Border.BackgroundProperty, "DiffAddBrush");
            else if (line.StartsWith('-') && !line.StartsWith("---")) border.Res(Border.BackgroundProperty, "DiffRemoveBrush");
            lines.Children.Add(border);
        }
        await Window.Dialogs.ShowAsync(path, lines, ["Close"], maxWidth: 900);
    }

    private void RefreshAgentAccess()
    {
        var text = SettingsPage.AccessIndicator(Workspace.Settings);
        _agentAccess.Content = "● " + text;
        _agentAccess.IsVisible = text.Length > 0 && !_composerCompact;
    }
}
