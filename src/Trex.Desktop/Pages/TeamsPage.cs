using Trex.Core.Integrations;
using Trex.Core.Skills;
using Trex.Core.Connections;
using Trex.Core.Teams;
using Trex.Core.Agents;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Teams are built around jobs: what the team accomplishes, what it needs and
/// how ready this computer is. Agents are chosen automatically from the ones
/// that are enabled. Setup shows every missing piece with the next step.
/// </summary>
public sealed partial class TeamsPage(MainWindow window) : AppPage(window)
{
    private readonly ContentControl _body = new();
    private string _toolSignature = "";
    private int _toolRefreshQueued;
    private JobTeam? _open;
    private bool _busy;
    private System.Diagnostics.Stopwatch _refreshTimer = System.Diagnostics.Stopwatch.StartNew();

    public override string Id => "teams";
    public override string Title => "Teams";
    public override string Icon => Icons.Team;

    protected override Control Build()
    {
        Workspace.SettingsChanged += Refresh;
        FollowScan(Refresh);
        Workspace.ConnectionsChanged += Refresh;
        Refresh();
        var view = Kit.Page(_body, 1200);
        // The jobs and probe events outlive this window (the probe's is static), so they are held only while the
        // page is on screen; OnShown refreshes whatever changed meanwhile.
        view.AttachedToVisualTree += (_, _) =>
        {
            Workspace.Core.Integrations.Jobs.Changed += OnJobsChanged;
            Trex.Core.Integrations.IntegrationProbe.Changed += OnProbeChanged;
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            Workspace.Core.Integrations.Jobs.Changed -= OnJobsChanged;
            Trex.Core.Integrations.IntegrationProbe.Changed -= OnProbeChanged;
        };
        return view;
    }

    public override void OnShown() => Refresh();

    /// <summary>What the team card's progress bar counts, named the way the checklist names it.</summary>
    internal static string ReadinessCountLabel(int ready, int total) => $"{ready} of {total} requirements ready";

    /// <summary>The badge on a team card: the count keeps its noun, singular or plural.</summary>
    /// <summary>A required item that still needs setting up: not ready, not optional, and actually checked.</summary>
    internal static bool NeedsSetUp(RequirementStatus item) =>
        item.State != RequirementState.Ready && item.Requirement.Level != RequirementLevel.Optional && !JobTeamService.IsUnchecked(item);

    /// <summary>A required item the check did not reach. It is listed, but it is not known to be missing.</summary>
    internal static bool NeedsCheck(RequirementStatus item) =>
        item.State != RequirementState.Ready && item.Requirement.Level != RequirementLevel.Optional && JobTeamService.IsUnchecked(item);


    /// <summary>
    /// What the loudest button says it will set up. One missing item is named, because the person needs to know what the click does;
    /// several are not counted, because the checklist heading two rows below already counts them, and a lone number in the corner of the
    /// page read as a second, contradicting count of the same thing.
    /// </summary>
    /// <summary>
    /// The banner's count of the items that block this team. "Required" is not repeated here: the checklist heading says the items are
    /// required and counts them, so a badge that said it again was the same word twice in one line.
    /// </summary>
    internal static string ReadinessLine(int blockers) =>
        $"{blockers} item{(blockers == 1 ? "" : "s")} block{(blockers == 1 ? "s" : "")} this team";

    internal static string SetUpActionLabel(IEnumerable<string> gap)
    {
        var labels = gap.Where(label => label.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        return labels.Length == 1 ? "Set up " + labels[0] : "Set up what this team needs";
    }

    /// <summary>
    /// Two different things were added into one number here, so "Hidden for this team (3)" could mean three hidden
    /// requirements, three declined services, or a mix. The label counts each on its own.
    /// </summary>
    internal static string HiddenAndDeclinedLabel(int hidden, int declined) => (hidden, declined) switch
    {
        (> 0, > 0) => $"{hidden} hidden, {declined} declined",
        (> 0, _) => $"{hidden} hidden",
        (_, > 0) => $"{declined} declined",
        _ => "none",
    };

    private static string Key(JobTeam team, TeamRequirement requirement) => team.Id + "/" + requirement.Id;
    private bool IsDeferred(string key) => Workspace.Settings.DeferredRequirements.Contains(key);
    private bool IsHidden(string key) => Workspace.Settings.HiddenRequirements.Contains(key);

    /// <summary>Choices are saved in the profile (settings.json), so a new release keeps them.</summary>
    private void Mark(List<string> list, string key, bool on)
    {
        if (on) { if (!list.Contains(key)) list.Add(key); } else list.Remove(key);
        Workspace.SaveSettings();
        Refresh();
    }

    /// <summary>Install jobs print often. The checklist redraws only when a job starts or ends.</summary>
    private void OnJobsChanged()
    {
        if (_open is null || Interlocked.Exchange(ref _toolRefreshQueued, 1) == 1) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _toolRefreshQueued, 0);
            var signature = string.Join("|", Workspace.Core.Integrations.Jobs.All().Select(job => job.Id + ":" + job.State));
            if (signature == _toolSignature) return;
            _toolSignature = signature;
            Refresh();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnProbeChanged()
    {
        if (_open is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(Refresh, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Opens a team's setup directly (used by search and the Home page).</summary>
    public void OpenSetup(string teamId)
    {
        _open = DepartmentCustomization.All(Workspace.Settings).FirstOrDefault(team => team.Id == teamId);
        Refresh();
    }

    private void Refresh()
    {
        _refreshTimer.Restart();
        if (_open is not null) { _open = DepartmentCustomization.All(Workspace.Settings).FirstOrDefault(team => team.Id == _open.Id); if (_open is not null) { _body.Content = BuildSetup(Configured(_open)); return; } }
        var active = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        var choice = TeamChoice.For(Workspace.Settings, Workspace.Project);
        var unavailable = choice.Mode == TeamMode.Specific && active is null;
        var categories = new WrapPanel { Orientation = Orientation.Horizontal }.FillCards();
        foreach (var team in DepartmentCustomization.Catalog(Workspace.Settings, Workspace.Project)) categories.Children.Add(TeamCard(team));
        _body.Content = Kit.Column(16,
            Kit.PageHeader("Teams", "Choose one workflow or combine Teams. T-Rex assigns enabled agents to the work.",
                Kit.Button("Pick a team", () => _ = TeamSelectionDialog.SelectAsync(Workspace, Window.Dialogs, UseTeam), "primary", Icons.Team)),
            Kit.Card(InUseRow(Kit.Icon(Icons.Team, 20, "AccentBrush"),
                Kit.Column(2, Kit.Text(choice.IsAuto ? "In use: " + AutoTeams.Name : active is null ? "In use: general work (no team)" : $"In use: {active.Name}", "subtitle"),
                    Kit.Text(choice.IsAuto ? "T-Rex reads each request and combines the teams it needs (for example Video, Voice and Quality for an ad). 3D is added only when you ask for it. Pick a team below to use one team for every request." : active is null ? "Requests use the agents you enabled, with no team rules. Pick a team below to use its rules, approvals and tools." : JobTeamCatalog.ApprovalText(active.Approval), "small")),
                choice.IsGeneral ? null : Kit.Button("Stop using this team", () => UseTeam(null), "subtle"))),
            unavailable ? Kit.Card(Kit.Text("The team you chose is not available any more. Choose another team below, or set this one up again. Your other settings are kept.", "small")) : null,
            BuildRecommendations(), categories);
    }


    private bool _fullCheck;

    /// <summary>
    /// A passive refresh shares a two-second budget across the cards, so a later card may not be checked at all; such items are shown
    /// as "not checked yet", never as missing. "Check again" runs a full check with no budget.
    /// </summary>
    private (IReadOnlyList<RequirementStatus> Statuses, int Ready, int Total, int RequiredMissing) Status(JobTeam team)
    {
        var budget = _fullCheck ? TimeSpan.MaxValue : TimeSpan.FromSeconds(2) - _refreshTimer.Elapsed;
        var statuses = Workspace.Core.Teams.Check(team, budget, tool => Workspace.ToolAccess(tool, team))
            .Select(ProjectAgentAuthentication).ToArray();
        var (ready, total, _) = JobTeamService.Progress(statuses);
        // One number for the whole page: the required items that still need setting up, by the same rule the checklist uses.
        var missing = statuses.Count(item => NeedsSetUp(item) && !IsHidden(Key(team, item.Requirement)));
        return (statuses, ready, total, missing);
    }

    private RequirementStatus ProjectAgentAuthentication(RequirementStatus status)
    {
        if (status.Requirement.Kind is not (RequirementKind.Agent or RequirementKind.EditingAgent)) return status;

        var candidates = Workspace.Settings.EnabledAgents
            .Select(Workspace.Core.Registry.Get)
            .Where(adapter => adapter is not null && (status.Requirement.Kind == RequirementKind.Agent || adapter.CanWriteFiles))
            .Select(adapter => (Adapter: adapter!, Detection: Workspace.Core.Registry.LastDetection(adapter!.Id), Auth: Workspace.Auth.GetValueOrDefault(adapter.Id)))
            .Where(item => item.Detection?.Status is AgentStatus.Supported or AgentStatus.Available or AgentStatus.AuthRequired or AgentStatus.Broken)
            .ToArray();
        if (candidates.Length == 0) return status;

        var checkedReady = candidates.FirstOrDefault(item => item.Detection!.Status == AgentStatus.Supported
            && item.Auth?.State is AuthState.SignedIn or AuthState.NotRequired);
        if (checkedReady.Adapter is not null)
        {
            var identity = checkedReady.Auth!.Identity;
            var detail = checkedReady.Auth.State == AuthState.NotRequired
                ? $"{checkedReady.Adapter.Name} is installed; no account is required."
                : identity.Length > 0
                    ? $"{checkedReady.Adapter.Name} sign-in was checked ({identity})."
                    : $"{checkedReady.Adapter.Name} sign-in was checked.";
            return status with { State = RequirementState.Ready, Detail = detail };
        }

        var allNeedAccount = candidates.All(item => item.Auth?.State == AuthState.SignedOut || item.Detection?.Status == AgentStatus.AuthRequired);
        if (allNeedAccount)
            return status with { State = RequirementState.NeedsAccount, Detail = "Installed agent needs sign-in. Check its account in Agents." };

        return status with { State = RequirementState.NeedsCheck, Detail = "Agent is installed; check its sign-in and connection in Agents." };
    }

    private Control TeamCard(JobTeam team)
    {
        var (statuses, ready, total, missing) = Status(team);
        var notChecked = statuses.Count(item => NeedsCheck(item) && !IsHidden(Key(team, item.Requirement)));
        var inUse = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project)?.Id == team.Id;
        var progress = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, total), Value = ready, Height = 6, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        // The bar counts requirements of every kind (programs, services, skills, connections), so it does not call them
        // tools, and the badge beside it says what is missing rather than leaving the noun off.
        AutomationProperties.SetName(progress, ReadinessCountLabel(ready, total));
        var body = Kit.Column(8,
            Kit.Row(8, Kit.Text(team.Name, "subtitle"), inUse ? Kit.Badge("In use", Tone.Accent) : null),
            Kit.Text(team.Summary, "small"),
            Kit.Text("Typical: " + string.Join(" · ", team.TypicalTasks.Take(3)), "caption"),
            Kit.Row(8, Kit.Text(CapabilityReadinessService.Label(CapabilityReadinessService.Aggregate(statuses)), "caption"),
                missing > 0 ? Kit.Badge(ReadinessLine(missing), Tone.Neutral) : notChecked > 0 ? Kit.Badge("Not checked yet", Tone.Neutral) : Kit.Badge("Core available", Tone.Success)),

            Kit.Row(8,
                Kit.Button(missing == 0 && ready == total ? "Details" : "Set up", () => OpenSetup(team.Id), missing == 0 ? "" : "primary", Icons.Tool),
                inUse ? null : Kit.Button("Use this team", () => UseTeam(team), missing == 0 ? "primary" : "", Icons.Check)));
        var toolBlocker = statuses.FirstOrDefault(status => status.Requirement.Kind == RequirementKind.Program
            && status.Requirement.Level == RequirementLevel.Required && status.State != RequirementState.Ready);
        if (toolBlocker is not null)
            body.Children.Add(Kit.Text(toolBlocker.Requirement.Label + " · " + toolBlocker.Detail, "caption"));
        if (toolBlocker?.State == RequirementState.NeedsPermission && Workspace.CurrentToolProfile is not null)
            body.Children.Add(Kit.Button("Allow team tools", () => _ = RunAsync(async () => { await Workspace.EnableProductionToolsAsync(team); }), "subtle"));
        foreach (var child in body.Children.OfType<TextBlock>()) child.TextWrapping = TextWrapping.Wrap;
        var card = Kit.Card(body, 14);
        card.Width = 340;
        card.Margin = new Thickness(0, 0, 12, 12);
        return card;
    }

    /// <summary>"Check again": checks every requirement with no time budget.</summary>
    private void CheckFully()
    {
        _fullCheck = true;
        try { Refresh(); }
        finally { _fullCheck = false; }
    }

    private void UseTeam(JobTeam? team)
    {
        if (Workspace.Project is null) Workspace.Settings.ActiveJobTeam = team?.Id ?? "";
        if (Workspace.Project is { } project)
        {
            DepartmentCustomization.SelectProjectTeam(project, team?.Id ?? "");


            Workspace.Core.SettingsStore.SaveProject(project);
        }
        Workspace.SaveSettings();
        if (team is not null) Window.Toast($"{team.Name} is in use", "New requests follow this team's rules. Change it any time on Home.", ToastKind.Success);
        Refresh();
    }

    // ----------------------------------------------------------------- setup

    private Control BuildSetup(JobTeam team)
    {
        var (statuses, ready, total, missing) = Status(team);
        var notChecked = statuses.Count(item => NeedsCheck(item) && !IsHidden(Key(team, item.Requirement)));
        var inUse = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project)?.Id == team.Id;
        var autoInstall = AutoInstallable(statuses);
        // The gap in the same words the badge uses: required and not ready, leaving out what the person set aside on purpose.
        var gap = statuses.Where(item => NeedsSetUp(item) && !IsHidden(Key(team, item.Requirement))).ToList();
        // A row the check did not reach is not known to be missing: it is listed under its own heading, not counted as setup work.
        var uncheckedRows = statuses.Where(item => NeedsCheck(item) && !IsHidden(Key(team, item.Requirement))).ToList();
        var optionalGap = statuses.Count(item => item.State != RequirementState.Ready && item.Requirement.Level == RequirementLevel.Optional
            && !IsHidden(Key(team, item.Requirement)));
        // The loudest button on this page closes the gap and says which gap. "Use this team" stays quiet while something required is missing,
        // and becomes the primary once nothing is: a page must not make its most prominent action select something it has just called incomplete.
        Control headerAction = inUse ? Kit.Badge("In use", Tone.Accent)
            : gap.Count > 0 && autoInstall.Count > 0
                ? Kit.Button(SetUpActionLabel(gap.Select(item => item.Requirement.Label)),
                    () => _ = SetUpEverythingAsync(team, autoInstall), "primary", Icons.Download)
                : Kit.Button("Use this team", () => UseTeam(team), gap.Count == 0 ? "primary" : "", Icons.Check);
        var header = Kit.PageHeader(team.Name, team.Summary, Kit.Row(8,
            Kit.Button("All teams", () => { _open = null; Refresh(); }, "subtle", Icons.Undo), headerAction));

        var progress = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, total), Value = ready, Height = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        var summary = Kit.Card(Kit.Column(10,
            Kit.Row(10, Kit.Text(CapabilityReadinessService.Label(CapabilityReadinessService.Aggregate(statuses)), "subtitle"),
                // Two counts, two levels, one line: "1 required item missing" beside "To set up (6)" read as a contradiction when the 6 were
                // optional. Both numbers are named now, so neither looks like the other's mistake.
                missing > 0 ? Kit.Badge(ReadinessLine(missing) + OptionalTail(optionalGap), Tone.Warning)
                    : notChecked > 0 ? Kit.Badge($"{notChecked} item{(notChecked == 1 ? "" : "s")} not checked yet", Tone.Neutral)
                    : Kit.Badge("Everything required is ready" + OptionalTail(optionalGap), Tone.Success)),

            Kit.Wrap(
                Kit.Button(_busy ? "Setting up..." : "Set up recommended", () => _ = SetUpEverythingAsync(team, autoInstall), "primary", Icons.Download, "Prepares recommended skills and shows remaining connection steps."),
                Kit.Button("Recheck everything", CheckFully, "", Icons.Refresh)),
            Kit.Button("Check connections", () => _ = RunAsync(() => CheckConnectionsAsync(team)), "subtle", Icons.Tool),
            Kit.Text("Suggestions here do not give T-Rex new permissions. Optional items are not needed to start.", "caption")));

        var checklist = Kit.Column(8);
        // Ready first, then what still needs setting up, then optional extras (the setup reads like a wizard).
        var readyItems = statuses.Where(item => item.State == RequirementState.Ready).ToList();
        // The button and this heading count the same list as the badge, so the three cannot disagree.
        var todo = gap;
        var optional = statuses.Where(item => item.State != RequirementState.Ready && item.Requirement.Level == RequirementLevel.Optional && !IsHidden(Key(team, item.Requirement))).ToList();
        // The level is in every heading: "Ready (1)" beside "To set up (6)" invited a reader to add them up and get seven.
        foreach (var (title, items) in new[] { ($"Required · ready ({readyItems.Count})", readyItems), ($"Required · to set up ({todo.Count})", todo), ($"Required · not checked yet ({uncheckedRows.Count})", uncheckedRows), ($"Optional · not set up ({optional.Count})", optional) })
        {
            if (items.Count == 0) continue;
            checklist.Children.Add(Kit.Text(title, "caption"));
            foreach (var status in items) checklist.Children.Add(RequirementRow(team, status));
        }
        var hidden = statuses.Where(item => IsHidden(Key(team, item.Requirement))).ToList();
        var declined = IntegrationCatalog.All.Where(entry => entry.TeamReasons.ContainsKey(team.Id) && Workspace.Settings.Integrations.GetValueOrDefault(entry.Id)?.Declined == true).ToList();
        if (hidden.Count + declined.Count > 0)
        {
            var list = Kit.Column(6);
            foreach (var item in hidden)
            {
                var captured = item;
                list.Children.Add(Kit.Row(10, Kit.Text(captured.Requirement.Label, "small"), Kit.Button("Restore", () => Mark(Workspace.Settings.HiddenRequirements, Key(team, captured.Requirement), false), "subtle")));
            }
            foreach (var entry in declined)
            {
                var captured = entry;
                list.Children.Add(Kit.Row(10, Kit.Text(captured.Name, "small"), Kit.Button("Restore", () => { Workspace.Core.Integrations.Undecline(captured.Id); Refresh(); }, "subtle")));
            }
            checklist.Children.Add(new Expander { Header = $"Hidden or declined for this team ({HiddenAndDeclinedLabel(hidden.Count, declined.Count)})", Content = list });
        }
        // Programs and services the team works with, with their connection state.
        var ui = new ConnectionUi(Window);
        var connections = Trex.Core.Connections.ConnectionService.ForTeam(Workspace.Connections(), team.Id);
        if (connections.Count > 0)
        {
            checklist.Children.Add(Kit.Text("Programs and services", "caption"));
            foreach (var item in connections) checklist.Children.Add(Kit.Panel(new Border { Padding = new Thickness(12, 8), Child = ui.Row(item) }));
        }
        var listed = team.Requirements.Select(requirement => requirement.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggestions = Workspace.Core.Integrations.RecommendedFor(team.Id).Where(view => !listed.Contains(view.Entry.Id)).ToList();
        if (suggestions.Count > 0)
        {
            checklist.Children.Add(Kit.Text("Optional open source tools", "caption"));
            checklist.Children.Add(Kit.Text("Suggested for this team. Nothing is installed unless you choose it.", "small", "Text2Brush"));
            foreach (var suggestion in suggestions)
            {
                var entry = suggestion.Entry;
                var buttons = new List<Control>();
                var done = suggestion.Status == IntegrationStatus.Installed;
                if (done) buttons.Add(Named(Kit.Button("Review in Tools", () => Window.Page<ConnectionsPage>("connections").OpenTool(entry.Id), "subtle"), "Review in Tools: " + entry.Name));
                else
                {
                    ToolButtons(buttons, entry, suggestion.Status == IntegrationStatus.Installing);
                    buttons.Add(Kit.Button(NeverAskLabel, () => { Workspace.Core.Integrations.Decline(entry.Id); Refresh(); }, "subtle", tooltip: "Stop suggesting this. You can restore it from the Hidden list."));
                }
                var wrap = Kit.Wrap(buttons.ToArray()); wrap.ItemSpacing = 8; wrap.LineSpacing = 6;
                checklist.Children.Add(Kit.Panel(new Border { Padding = new Thickness(12, 8), Child = Kit.Column(4,
                    Kit.Row(8, Kit.Text(entry.Name, "body"), suggestion.Status == IntegrationStatus.Installing ? new BusySpinner(14) : null,
                        done ? Kit.Badge("Installed · Ready", Tone.Success, Icons.Check)
                        : Kit.Badge(suggestion.Status == IntegrationStatus.Installing ? "Installing…" : suggestion.Status == IntegrationStatus.Failed ? "Install failed" : "Suggested", suggestion.Status == IntegrationStatus.Failed ? Tone.Danger : Tone.Accent),
                        Kit.Text(entry.License, "caption", "Text3Brush")),
                    Kit.Text(suggestion.RecommendedReason ?? "", "small"),
                    suggestion.Status == IntegrationStatus.Failed ? Kit.Text(suggestion.Detail, "caption", "DangerBrush") : null,
                    wrap) }));
            }
        }

        var about = Kit.Card(Kit.Column(8,
            Kit.Text("What this team does", "subtitle"),
            Kit.Text("Typical tasks", "caption"), Bullets(team.TypicalTasks),
            Kit.Text("Outputs", "caption"), Bullets(team.Outputs),
            Kit.Text("Responsibilities", "caption"), Bullets(team.Roles.Select(role => $"{role.Name} · {role.Activation} · {(role.Enabled ? "enabled" : "disabled")}: {role.Responsibility}")),
            Kit.Text("Workflow stages", "caption"), Bullets(team.WorkflowStages),
            Kit.Text("Quality gates", "caption"), Bullets(team.QualityGates.Select(gate => $"{gate.Name}: {gate.Evidence}")),
            Kit.Text("Memory priorities", "caption"), Bullets(team.MemoryProfile.Priorities),
            Kit.Text("Handoff", "caption"), Bullets(team.HandoffFields),
            Kit.Text("Files it works with", "caption"), Bullets(team.InputFiles),
            Kit.Text("Always asks you before", "caption"), Bullets(team.SensitiveActions),
            team.PremiumAlternatives.Count > 0 ? Kit.Text("Paid tools it works alongside", "caption") : null,
            team.PremiumAlternatives.Count > 0 ? Bullets(team.PremiumAlternatives) : null,
            Kit.Text("Permissions", "caption"), Kit.Text(JobTeamCatalog.ApprovalText(team.Approval), "small"),
            team.Approval is ApprovalLevel.ComputerControl or ApprovalLevel.ExternalCommunication or ApprovalLevel.Sensitive or ApprovalLevel.BrowserActions
                ? Kit.Badge(Trex.Core.Orchestration.ApprovalPromises.Badge, Tone.Info, Icons.Shield) : null,
            team.Efficiency == EfficiencyHint.LocalFirst ? Kit.Badge(Trex.Core.Orchestration.LocalOnlyPolicy.Promise, Tone.Success, Icons.Computer) : null,
            team.Efficiency == EfficiencyHint.LocalFirst ? Kit.Text(Trex.Core.Orchestration.LocalOnlyPolicy.LockNote, "caption") : null,
            Kit.Text("Agents", "caption"),
            Kit.Text(team.Efficiency == EfficiencyHint.LocalFirst ? "Uses local agents (Ollama) only." : "T-Rex picks from your enabled agents; the leader plans and the others do the tasks that fit them.", "small")), 16);
        foreach (var text in ((StackPanel)about.Child!).Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;

        var advanced = new Expander { Header = "Advanced · workflow, roles and permissions", Content = about };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 16 };
        columns.Children.Add(Kit.Card(Kit.Column(10, Kit.Text("Setup checklist", "subtitle"), checklist), 16));
        Grid.SetColumn(advanced, 1);
        columns.Children.Add(advanced);
        var configure = Kit.Wrap(Kit.Button("Configure", () => _ = ConfigureAsync(team)), Kit.Button("Duplicate", () => _ = DuplicateAsync(team)),
            Kit.Button("Combine teams", () => _ = CombineAsync(team)), Kit.Button("Reset defaults", () => _ = ResetAsync(team)),
            team.OriginId.Length > 0 ? Kit.Button("Delete custom team", () => _ = DeleteAsync(team)) : null);
        var content = Kit.Column(16, header, summary, Kit.Column(4, Kit.Text("Outputs", "subtitle"), Bullets(team.Outputs)),
            configure, Kit.Wrap(
                Kit.Button("Tools and connectors", () => Window.Navigate("connections"), "subtle")), columns);
        bool? wasNarrow = null;
        content.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 820;
            // Only crossing the breakpoint changes the layout; a drag does not rebuild it per pixel.
            if (wasNarrow == narrow) return;
            wasNarrow = narrow;
            columns.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("3*,2*");
            columns.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
            columns.RowSpacing = 16;
            Grid.SetColumn(advanced, narrow ? 0 : 1);
            Grid.SetRow(advanced, narrow ? 1 : 0);
        };
        return content;
    }

    private static Control Bullets(IEnumerable<string> items) => Kit.Column(6, items.Select(item => (Control?)Kit.Text("• " + item, "small")).ToArray());

    private Control RequirementRow(JobTeam team, RequirementStatus status)
    {
        var requirement = status.Requirement;
        var skipped = IsDeferred(Key(team, requirement));
        var installJob = requirement.Kind == RequirementKind.Integration ? Workspace.Core.Integrations.Jobs.Get(requirement.Id) : null;
        var (text, tone) = status.State switch
        {
            RequirementState.Ready => ("Ready", Tone.Success),
            RequirementState.NeedsCheck when JobTeamService.IsUnchecked(status) => ("Not checked yet", Tone.Neutral),
            RequirementState.NeedsCheck when requirement.Kind is RequirementKind.Agent or RequirementKind.EditingAgent => ("Installed · check connection", Tone.Warning),
            RequirementState.NotOnThisSystem => ("Not for this system", Tone.Neutral),
            RequirementState.NeedsAccount => ("Needs account", Tone.Warning),
            RequirementState.NeedsDependency => ("Needs prerequisite", Tone.Warning),
            RequirementState.Disabled => ("Disabled / not attached", Tone.Warning),
            RequirementState.NeedsPermission => ("Needs permission", Tone.Warning),
            RequirementState.NeedsConfiguration => ("Needs configuration", Tone.Warning),
            RequirementState.NeedsCheck => ("Needs check", Tone.Warning),
            RequirementState.Unavailable => ("Unavailable", Tone.Warning),
            RequirementState.NotInstalled => ("Not installed", requirement.Level == RequirementLevel.Required ? Tone.Warning : Tone.Neutral),
            _ => ("Not ready", requirement.Level == RequirementLevel.Required ? Tone.Warning : Tone.Neutral),
        };
        if (installJob is { Active: true }) (text, tone) = ("Installing…", Tone.Accent);
        else if (installJob is { State: InstallJobState.Failed } && status.State != RequirementState.Ready) (text, tone) = ("Install failed", Tone.Danger);
        var kind = requirement.Kind switch { RequirementKind.Skill => "Skill", RequirementKind.Program => "Program", RequirementKind.Integration => "Connection", RequirementKind.LocalModel => "Local model", _ => "Agent" };
        var info = Kit.Column(2,
            Kit.Wrap(Kit.Text(requirement.Label, "body"), installJob is { Active: true } ? new BusySpinner(14) : null, Kit.Badge(text, tone),
                skipped && status.State != RequirementState.Ready ? Kit.Badge("Skipped for now", Tone.Neutral) : null),
            Kit.Text($"{kind} · {requirement.Why}", "small"),
            installJob is { Active: true } ? Kit.Text(installJob.Message, "caption", "AccentBrush") : installJob is { State: InstallJobState.Failed } && status.State != RequirementState.Ready ? Kit.Text(installJob.Message, "caption", "DangerBrush")
                : status.Detail.Length > 0 ? Kit.Text(status.Detail, "caption") : null,
            requirement.FreeAlternative.Length > 0 && status.State != RequirementState.Ready
                ? Kit.Badge(requirement.FreeAlternative.StartsWith("Free", StringComparison.Ordinal) ? requirement.FreeAlternative : "Free option: " + requirement.FreeAlternative, Tone.Success) : null,
            requirement.PaidOption.Length > 0 && status.State != RequirementState.Ready ? Kit.Text("Advanced option: " + requirement.PaidOption, "caption") : null);
        foreach (var block in info.Children.OfType<TextBlock>()) block.TextWrapping = TextWrapping.Wrap;
        var actions = status.State is RequirementState.Ready or RequirementState.NotOnThisSystem ? Kit.Row(6) : Actions(team, status);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        // A grid, not a row: a horizontal stack gives the text unlimited width, so it would never wrap.
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        line.Children.Add(Kit.Icon(status.State == RequirementState.Ready ? Icons.Check : Icons.Dot, 16, status.State == RequirementState.Ready ? "SuccessBrush" : "Text3Brush"));
        Grid.SetColumn(info, 1);
        line.Children.Add(info);
        row.Children.Add(line);
        Grid.SetColumn(actions, 1);
        actions.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(actions);
        return Kit.Panel(new Border { Padding = new Thickness(12, 10), Child = row });
    }

    private StackPanel Actions(JobTeam team, RequirementStatus status)
    {
        var requirement = status.Requirement;
        var buttons = new List<Control>();
        switch (requirement.Kind, status.State)
        {
            case (RequirementKind.Skill, RequirementState.NotInstalled):
                buttons.Add(Kit.Button("Install", () => _ = RunAsync(() => Window.Page<SkillsPage>("skills").SetupSkillForTeamAsync(requirement.Id, team.Id)), "primary", Icons.Download));
                break;
            case (RequirementKind.Skill, RequirementState.NeedsAccount):
                buttons.Add(Kit.Button("Connect", () => _ = RunAsync(() => Window.Page<SkillsPage>("skills").SetupSkillForTeamAsync(requirement.Id, team.Id)), "primary", Icons.Lock));
                break;
            case (RequirementKind.Skill, RequirementState.NeedsDependency):
                if (status.ActionUrl is { } dependency) buttons.Add(Kit.Button("Get the program", () => OpenUrl(dependency), "", Icons.External));
                buttons.Add(Kit.Button("Details", () => _ = RunAsync(() => Window.Page<SkillsPage>("skills").SetupSkillForTeamAsync(requirement.Id, team.Id)), "subtle"));
                break;
            case (RequirementKind.Skill, _):
                buttons.Add(Kit.Button("Details", () => _ = RunAsync(() => Window.Page<SkillsPage>("skills").SetupSkillForTeamAsync(requirement.Id, team.Id)), "subtle"));
                break;
            case (RequirementKind.Program, RequirementState.NotInstalled) when ProductionTools.FindDefinition(requirement.Id) is { } tool
                && Workspace.Core.ProductionTools.IsCompatible(tool):
                buttons.Add(Kit.Button("Install " + tool.Name, () => _ = RunAsync(() => Window.Page<ConnectionsPage>("connections").InstallProductionToolAsync(tool)), "primary", Icons.Download));
                break;
            case (RequirementKind.Program, RequirementState.NotInstalled) when requirement.Id == "ffmpeg" && Workspace.Core.Platform.FindExecutable("winget") is not null:
                buttons.Add(Named(Kit.Button(Workspace.Core.Integrations.Jobs.Get("program:ffmpeg") is { Active: true } ? "Installing FFmpeg…" : "Install FFmpeg", () => _ = InstallFfmpegAsync(), "primary", Icons.Download,
                    "Runs: winget install --id Gyan.FFmpeg --version 9.1 --exact (your user account only), then checks that ffmpeg can be found."), "Install: FFmpeg"));
                break;
            case (RequirementKind.Program, _):
                if (status.State == RequirementState.NeedsPermission && ProductionTools.FindDefinition(requirement.Id) is not null)
                    buttons.Add(Kit.Button("Review access", () => Window.Page<ConnectionsPage>("connections").ShowProductionTool(requirement.Id), "subtle", Icons.Lock));
                if (status.ActionUrl is { } download) buttons.Add(Kit.Button("Official download", () => OpenUrl(download), "", Icons.External, "Opens the maker's own page in your browser. T-Rex does not install programs."));
                break;
            case (RequirementKind.Integration, RequirementState.Missing) when requirement.Id == AutodeskBridge.SkillId:
                buttons.Add(Kit.Button("Connect Revit/AutoCAD", () => _ = new ConnectWizard(Window).BridgeAsync(), "primary", Icons.Tool));
                break;
            case (RequirementKind.Integration, _) when requirement.Id == AutodeskBridge.SkillId:
                buttons.Add(Kit.Button("Install and connect", () => _ = new ConnectWizard(Window).BridgeAsync(), "primary", Icons.Tool));
                break;
            case (RequirementKind.LocalModel, _):
                buttons.Add(status.TurnOnInAgents
                    ? Kit.Button("Open AI Team", () => Window.Navigate("agents"), "primary", Icons.Agent)
                    : Kit.Button("Get Ollama", () => OpenUrl(status.ActionUrl ?? "https://ollama.com/download"), "", Icons.External));
                break;
            case (RequirementKind.Agent, _):
            case (RequirementKind.EditingAgent, _):
                buttons.Add(Kit.Button("Open AI Team", () => Window.Navigate("agents"), "primary", Icons.Agent));
                break;
        }
        if (requirement.Kind == RequirementKind.Program && ProductionTools.FindDefinition(requirement.Id) is { } program && status.State != RequirementState.NotOnThisSystem)
        {
            buttons.Add(Named(Kit.Button("Locate executable…", () => _ = RunAsync(() => Window.Page<ConnectionsPage>("connections").ChooseProductionExecutableAsync(program)), "subtle", Icons.Folder,
                "Choose an existing " + program.Name + " program on this computer. T-Rex checks it, saves the location in your profile and keeps it for every release."), "Locate executable: " + program.Name));
            buttons.Add(Named(Kit.Button("Re-check", () => _ = RecheckProgramAsync(program), "subtle", Icons.Refresh, "Looks again on this computer and runs the version check."), "Re-check: " + program.Name));
            buttons.Add(Named(Kit.Button("Review in Tools", () => Window.Page<ConnectionsPage>("connections").OpenTool(program.Id), "subtle"), "Review in Tools: " + program.Name));
        }
        if (requirement.Kind == RequirementKind.Integration && requirement.Id != AutodeskBridge.SkillId && IntegrationCatalog.Get(requirement.Id) is { } project)
            ToolButtons(buttons, project, installJobActive: Workspace.Core.Integrations.Jobs.Get(project.Id) is { Active: true });
        if (requirement.FreeAlternative.Length > 0 && !requirement.FreeAlternative.StartsWith("Free", StringComparison.Ordinal))
            buttons.Add(Kit.Button("Use free alternative", () => _ = UseFreeAlternativeAsync(team, requirement), "subtle", tooltip: requirement.FreeAlternative));
        if (requirement.Level != RequirementLevel.Required)
        {
            var key = Key(team, requirement);
            var deferred = IsDeferred(key);
            buttons.Add(Kit.Button(deferred ? "Restore suggestion" : SkipLabel, () => Mark(Workspace.Settings.DeferredRequirements, key, !deferred), "subtle", tooltip: "Skip this for now. It stays in the list and comes back."));
            buttons.Add(Named(Kit.Button(NeverAskLabel, () => Mark(Workspace.Settings.HiddenRequirements, key, true), "subtle", tooltip: "Stop asking for this. You can restore it from the Hidden list."), NeverAskLabel + ": " + requirement.Label));
        }
        var panel = Kit.Column(6, buttons.ToArray());
        panel.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var button in buttons) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return panel;
    }

    private async Task InstallFfmpegAsync()
    {
        var core = Workspace.Core;
        var task = core.Integrations.InstallProgramAsync("ffmpeg", "FFmpeg", "Gyan.FFmpeg", "9.1", () => core.Platform.FindExecutable("ffmpeg"), CancellationToken.None);
        Refresh();
        var result = await task;
        Window.Toast(result.Succeeded ? "FFmpeg installed" : "FFmpeg could not be installed", result.Message, result.Succeeded ? ToastKind.Success : ToastKind.Error);
        Refresh();
    }

    /// <summary>Install (through the install jobs), Cancel, Review in Tools and Re-check for one GitHub library project.</summary>
    private void ToolButtons(List<Control> buttons, IntegrationEntry entry, bool installJobActive)
    {
        var tools = Window.Page<ConnectionsPage>("connections");
        if (installJobActive)
            buttons.Add(Kit.Button("Cancel", () => { Workspace.Core.Integrations.CancelInstall(entry.Id); Refresh(); }, "subtle", Icons.Stop));
        else if (entry.Install == IntegrationInstall.Command)
        {
            var retry = Workspace.Core.Integrations.Jobs.Get(entry.Id) is { State: InstallJobState.Failed };
            buttons.Add(Named(Kit.Button(retry ? "Retry install" : "Install " + entry.Name, () => { tools.StartInstall(entry); Refresh(); }, "primary", Icons.Download,
                Trex.Core.Integrations.ToolFits.For(entry, Workspace.Core.Computer).Line + "\nRuns: " + entry.InstallCommandText + " (your user account only)"), (retry ? "Retry install: " : "Install: ") + entry.Name));
        }
        else
        {
            buttons.Add(Kit.Button("Install guide", () => OpenUrl(entry.InstallUrl), "primary", Icons.External, "Opens the project's own install steps."));
            buttons.Add(Kit.Button("I installed it", () => { Workspace.Core.Integrations.MarkInstalled(entry.Id); Refresh(); }, "subtle"));
        }
        buttons.Add(Named(Kit.Button("Review in Tools", () => tools.OpenTool(entry.Id), "subtle"), "Review in Tools: " + entry.Name));
        buttons.Add(Named(Kit.Button("Re-check", () => _ = RecheckProjectAsync(entry), "subtle", Icons.Refresh, "Looks again on this computer."), "Re-check: " + entry.Name));
    }

    private static Button Named(Button button, string name) { AutomationProperties.SetName(button, name); return button; }

    private async Task RecheckProjectAsync(IntegrationEntry entry)
    {
        await Task.Run(() => Workspace.Core.Integrations.Recheck(entry));
        Workspace.NotifyConnectionsChanged();
    }

    private async Task RecheckProgramAsync(ProductionTool tool)
    {
        if (Workspace.Core.Platform is Trex.Core.Platform.PlatformServiceBase local) local.RefreshSearchPath();
        try
        {
            var status = Workspace.Core.ProductionTools.Inspect(tool);
            if (status.Executable is not null) await Workspace.Core.ProductionTools.VerifyAsync(status, CancellationToken.None, refresh: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        { Window.Toast(tool.Name, Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
        Workspace.NotifyConnectionsChanged();
    }

    /// <summary>The free option for a requirement: opens or installs it when T-Rex can, and marks the requirement handled.</summary>
    private async Task UseFreeAlternativeAsync(JobTeam team, TeamRequirement requirement)
    {
        var text = requirement.FreeAlternative;
        if (text.Contains("LibreOffice", StringComparison.OrdinalIgnoreCase)) OpenUrl(ProgramDetector.Describe("libreoffice").Url);
        else if (text.Contains("OpenCode", StringComparison.OrdinalIgnoreCase)) Window.Navigate("agents");
        else if (requirement.FreeSkillId.Length > 0)
        {
            await Window.Page<SkillsPage>("skills").InstallByIdAsync(requirement.FreeSkillId);
            // A cancelled or failed install leaves the requirement open.
            if (!Workspace.Core.Skills.Installed().Any(skill => skill.Id == requirement.FreeSkillId)) return;
        }
        else { await Window.Dialogs.MessageAsync("Free alternative", text); }
        Mark(Workspace.Settings.DeferredRequirements, Key(team, requirement), true);
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        finally { Refresh(); }
    }

    private void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) Workspace.Core.Platform.OpenUrl(uri);
    }

    /// <summary>The optional count, named as optional so it can never be read as part of the required total.</summary>
    private static string OptionalTail(int optional) => optional > 0 ? $" · {optional} optional not set up" : "";

    /// <summary>
    /// What the suggestions block says when no project is open. The same voice as the Permissions reason line: name what is missing first,
    /// then what the block would do. It used to describe the feature and leave a person to work out why nothing was there, which reads as a
    /// control that cannot do its job.
    /// </summary>
    /// <summary>
    /// The two answers a checklist row offers besides Install, in words that say which is which. "Not now" and "Not for me" sat side by side with
    /// nothing on screen distinguishing them, and one of them was permanent, so a permanent decision could be taken from a button that read as
    /// temporary. The temporary one says it comes back; the permanent one says what it does.
    /// </summary>
    internal const string SkipLabel = "Skip for now";
    internal const string NeverAskLabel = "Don't ask for this again";

    internal const string SuggestionsNeedProject =
        "Open a project first. Suggestions read the project's files offline and never change your selection.";

    /// <summary>Free catalog skills that need no account and can be installed on this system.</summary>
    private List<SkillManifest> AutoInstallable(IReadOnlyList<RequirementStatus> statuses)
    {
        return statuses
            .Where(status => status.Requirement.Kind == RequirementKind.Skill && status.Requirement.Level != RequirementLevel.Optional && status.State == RequirementState.NotInstalled && !IsDeferred((_open?.Id ?? "") + "/" + status.Requirement.Id) && !IsHidden((_open?.Id ?? "") + "/" + status.Requirement.Id))
            .Select(status => Workspace.Core.Skills.ManifestOf(status.Requirement.Id))
            .OfType<SkillManifest>()
            .Where(skill => !skill.RequiresAccount && Workspace.Core.Skills.CheckCompatibility(skill, Workspace.Settings.EnabledAgents).Installable)
            .ToList();
    }

    private JobTeam Configured(JobTeam team) => Workspace.Project?.Department == team.Id ? DepartmentCustomization.Apply(team, Workspace.Project.DepartmentOverride) : team;

    /// <summary>The "In use" card: the text column takes the width left beside the icon and the button, so its sentences wrap instead of running past the card edge.</summary>
    internal static Grid InUseRow(Control icon, Control text, Control? action)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        icon.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(icon);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (action is not null) { action.VerticalAlignment = VerticalAlignment.Top; Grid.SetColumn(action, 2); row.Children.Add(action); }
        return row;
    }

    /// <summary>The reason on one line; the files it was read from can be many, and the whole list is in the tooltip.</summary>
    private static TextBlock Tipped(string text)
    {
        var line = Kit.Text(text, "small");
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(line, text);
        return line;
    }

    private Control BuildRecommendations()
    {
        var project = Workspace.Project;
        if (project is null) return Kit.Text(SuggestionsNeedProject, "caption");
        var evidence = ProjectRecommendations.Inspect(project.Path, project.IgnoredFolders);
        var suggestions = ProjectRecommendations.Suggest(evidence, DepartmentCustomization.Resolve(Workspace.Settings, project)?.Efficiency == EfficiencyHint.LocalFirst, project.DismissedDepartmentSuggestions);
        var content = Kit.Column(6, Kit.Text("Suggested for this project", "subtitle"));
        foreach (var suggestion in suggestions)
        {
            var team = JobTeamCatalog.Get(suggestion.TeamId)!;
            content.Children.Add(Kit.Column(4, Tipped(team.Name + ": " + suggestion.Reason), Kit.Text(string.Join(" · ", suggestion.Capabilities), "caption"),
                Kit.Wrap(Kit.Button("Inspect suggestion", () => OpenSetup(team.Id)), Kit.Button("Dismiss", () => { project.DismissedDepartmentSuggestions.Add(team.Id); Workspace.Core.SettingsStore.SaveProject(project); Refresh(); }, "subtle"))));
        }
        if (suggestions.Count == 0) content.Children.Add(Kit.Text("No confident stack suggestion. Choose any team below.", "caption"));
        return Kit.Card(content);
    }

    private async Task ConfigureAsync(JobTeam team)
    {
        var destinationProject = Workspace.Project;
        var profileOnly = destinationProject is null;
        var previous = (profileOnly ? Workspace.Settings.DepartmentOverrides.GetValueOrDefault(team.Id)
            : destinationProject!.Department == team.Id ? destinationProject.DepartmentOverride : null) ?? new DepartmentOverride();
        var name = new TextBox { Text = team.Name, PlaceholderText = "Team name" };
        var addedSkills = new TextBox { Text = string.Join(", ", previous.AddedSkills), PlaceholderText = "Additional skill IDs, comma separated" };
        var addedTools = new TextBox { Text = string.Join(", ", previous.AddedTools), PlaceholderText = "Additional tool/provider IDs, comma separated" };
        var removed = new TextBox { Text = string.Join(", ", previous.RemovedRequirements), PlaceholderText = "Optional/recommended IDs to remove" };
        var instructions = new TextBox { Text = previous.Instructions, AcceptsReturn = true, MinHeight = 70, MaxHeight = 180 };
        var knowledge = new TextBox { Text = string.Join(", ", previous.KnowledgePriorities), PlaceholderText = "Retrieval priorities, comma separated" };
        var limit = new NumericUpDown { Minimum = 0, Maximum = 100, Value = previous.MaximumInvocations ?? 0, FormatString = "0" };
        var approval = new ComboBox
        {
            ItemsSource = Enum.GetValues<ApprovalLevel>(), SelectedItem = previous.Approval ?? team.Approval,
            ItemTemplate = new FuncDataTemplate<ApprovalLevel>((level, _) => Kit.Text(JobTeamCatalog.ApprovalLabel(level), "body")),
        };
        var body = Kit.Column(8, Kit.Text(profileOnly ? "Saved in this profile. What T-Rex may actually do still depends on the approvals you give for each request." : "Saved for " + destinationProject!.Name + ". This destination remains bound while the dialog is open.", "small"), Kit.Text("Name", "caption"), name,
            Kit.Text("Team instructions", "caption"), instructions, knowledge,
            Kit.SettingRow("Agent calls per request", "Zero inherits the application limit. Team limits can only reduce it.", limit),
            Kit.Text("Skills / tools", "caption"), addedSkills, addedTools, Kit.Text("Remove recommendations (required requirements remain)", "caption"), removed,
            Kit.Text("Recommended approval level (a suggestion, never a permission)", "caption"), approval);
        var roles = new List<(DepartmentRole Role, CheckBox Enabled, TextBox Agent, TextBox Model)>();
        foreach (var role in team.Roles)
        {
            var enabled = new CheckBox { Content = role.Name + " · " + role.Activation, IsChecked = role.Enabled };
            var agent = new TextBox { Text = role.AgentId, PlaceholderText = "Agent ID, empty = automatic" };
            var model = new TextBox { Text = role.ModelId, PlaceholderText = "Model ID, empty = selected default" };
            AutomationProperties.SetName(agent, role.Name + " agent pin"); AutomationProperties.SetName(model, role.Name + " model pin");
            roles.Add((role, enabled, agent, model));
            body.Children.Add(Kit.Column(4, enabled, Kit.Text(role.Responsibility, "caption"), agent, model));
        }
        body.Children.Add(Kit.Text("A pinned agent or model has to be available when the request runs. Turning off risk review does not skip a safety check that must run. Anything that no longer matches stays on screen so you can fix it.", "caption"));
        if (await Window.Dialogs.ShowAsync("Configure " + team.Name, body, ["Save", "Cancel"]) != 0) return;
        static List<string> Ids(string? text) => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        var overlay = new DepartmentOverride { Name = name.Text, AddedSkills = Ids(addedSkills.Text), AddedTools = Ids(addedTools.Text), RemovedRequirements = Ids(removed.Text), Approval = approval.SelectedItem is ApprovalLevel level ? level : team.Approval };
        overlay.Instructions = instructions.Text?.Trim() ?? "";
        overlay.KnowledgePriorities = Ids(knowledge.Text);
        overlay.MaximumInvocations = limit.Value > 0 ? (int)limit.Value.Value : null;
        foreach (var row in roles) { overlay.EnabledRoles[row.Role.Id] = row.Enabled.IsChecked == true; overlay.AgentPins[row.Role.Id] = row.Agent.Text?.Trim() ?? ""; overlay.ModelPins[row.Role.Id] = row.Model.Text?.Trim() ?? ""; }
        if (profileOnly) { Workspace.Settings.DepartmentOverrides[team.Id] = overlay; Workspace.SaveSettings(); }
        else { destinationProject!.Department = team.Id; destinationProject.UseGeneralWork = false; destinationProject.DepartmentOverride = overlay; Workspace.Core.SettingsStore.SaveProject(destinationProject); Workspace.SaveSettings(); }
        _open = DepartmentCustomization.Apply(team, overlay); Refresh();
    }

    private async Task DuplicateAsync(JobTeam team)
    {
        var name = new TextBox { Text = team.Name + " copy" };
        if (await Window.Dialogs.ShowAsync("Duplicate team", Kit.Column(8, Kit.Text("Creates a separate copy of this team. The original stays as it is.", "small"), name), ["Create", "Cancel"]) != 0) return;
        var duplicate = DepartmentCustomization.Duplicate(team, string.IsNullOrWhiteSpace(name.Text) ? team.Name + " copy" : name.Text);
        Workspace.Settings.CustomJobTeams.Add(duplicate); Workspace.SaveSettings(); _open = duplicate; Refresh();
    }

    private Task CombineAsync(JobTeam primary) => TeamSelectionDialog.SelectAsync(Workspace, Window.Dialogs, UseTeam, primary);

    private async Task ResetAsync(JobTeam team)
    {
        var project = Workspace.Project;
        if (await Window.Dialogs.MessageAsync("Reset team defaults?", "Clears saved name, role enablement, agent/model pins, skills/tools and permission recommendations for " + team.Name + (project is null ? " in this profile." : " in project " + project.Name + ". Profile defaults remain.") + " Installed skills, accounts and memory are retained.", "Reset", "Cancel") != 0) return;
        if (project is null) Workspace.Settings.DepartmentOverrides.Remove(team.Id);
        else { project.DepartmentOverride = null; Workspace.Core.SettingsStore.SaveProject(project); }
        Workspace.SaveSettings(); _open = DepartmentCustomization.All(Workspace.Settings).FirstOrDefault(item => item.Id == team.Id); Refresh();
    }

    private async Task DeleteAsync(JobTeam team)
    {
        var projects = Workspace.Core.SettingsStore.AllProjects().Where(project => project.Department == team.Id).ToArray();
        if (await Window.Dialogs.MessageAsync("Delete this custom team?", $"Clear {projects.Length} affected project selections and delete {team.Name}? Skills, accounts and memory are retained.", "Delete and clear selections", "Cancel") != 0) return;
        foreach (var project in projects) { project.Department = ""; project.DepartmentOverride = null; Workspace.Core.SettingsStore.SaveProject(project); }
        if (Workspace.Project?.Department == team.Id) { Workspace.Project.Department = ""; Workspace.Project.DepartmentOverride = null; }
        Workspace.Settings.CustomJobTeams.RemoveAll(item => item.Id == team.Id); Workspace.Settings.DepartmentOverrides.Remove(team.Id);
        if (Workspace.Settings.ActiveJobTeam == team.Id) Workspace.Settings.ActiveJobTeam = "";
        Workspace.SaveSettings(); _open = null; Refresh();
    }
    private async Task SetUpEverythingAsync(JobTeam team, List<SkillManifest> skills)
    {
        if (_busy) return;
        _busy = true;
        try { await Window.Page<SkillsPage>("skills").SetupForTeamAsync(team, skills.Select(skill => skill.Id).ToList()); }
        finally { _busy = false; Refresh(); }
    }
}
