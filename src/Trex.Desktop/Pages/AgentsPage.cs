using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

/// <summary>Agents on this computer, how work is routed, and saved teams.</summary>
public sealed class AgentsPage(MainWindow window) : AppPage(window)
{
    private readonly StackPanel _agents = new() { Spacing = 12 };
    private readonly StackPanel _optionalAgents = new() { Spacing = 6 };
    private readonly SectionExpansion _sections = new();
    private static readonly string[] FeaturedAgents = ["claude-code", "codex", "antigravity", "opencode", "hermes"];

    /// <summary>The one agent a first-time user is pointed at when none is installed yet.</summary>
    internal const string RecommendedAgent = "claude-code";

    /// <summary>One line above the install cards, so "four identical Install buttons" reads as a choice, not a checklist.</summary>
    internal const string InstallOneLine = "Install one to start. You can add more later.";
    private readonly StackPanel _routing = new() { Spacing = 8 };
    private readonly StackPanel _teams = new() { Spacing = 8 };
    private readonly StackPanel _detected = new() { Spacing = 8 };
    private readonly StackPanel _providers = new() { Spacing = 8 };
    private Button? _scan;

    public override string Id => "agents";
    public override string Title => "AI Team";
    public override string Icon => Icons.Agent;

    protected override Control Build()
    {
        FollowScan(Refresh);
        Workspace.SessionChanged += RefreshSoon;
        _scan = Kit.Button("Scan again", () => _ = Workspace.ScanAsync(), "", Icons.Refresh, "Look for newly installed agents and check them");
        var page = Kit.Column(24,
            Kit.PageHeader("AI Team", "Turn on the agents T-Rex may use. A team adds the rules, checks and tools for one kind of work.",
                Kit.Wrap(_scan, Kit.Button("Teams", () => Window.Navigate("teams"), "primary", Icons.Team))),
            ProfessionalReviewExamples.Build(Workspace.Core),
            Kit.Column(0, Kit.SectionHeader("Your agents", "Status comes from a version check and the agent's own sign-in; no model quota is used."), _agents),
            _optionalAgents,
            new Expander { Header = "Advanced · routing and AI services", HorizontalAlignment = HorizontalAlignment.Stretch, Content = Kit.Column(16,
            Kit.Column(0, Kit.SectionHeader("How work is shared", "Pick a preset. Exact numbers are under Advanced."), _routing),
            Kit.Column(0, Kit.SectionHeader("Saved agent groups", "Saved groups of agents you can reuse. Teams are set up above.", Kit.Button("New group", () => _ = EditTeamAsync(null), "", Icons.Plus)), _teams),
            Kit.Column(0, Kit.SectionHeader("Custom AI endpoints", "Optional. Point an agent at an endpoint of your own. Each one keeps its own sign-in and privacy settings.",
                Kit.Button("Connect another AI service", () => _ = AddCustomProviderAsync(), "", Icons.Plus)), _providers),
            Kit.Column(0, Kit.SectionHeader("Other tools on this computer", "Editors you can open projects in, and agents T-Rex does not drive yet."), _detected)) });
        Refresh();
        return _root = Kit.Page(page);
    }

    public override void OnShown()
    {
        Refresh();
        if (Workspace.Scan is null && !Workspace.Scanning) _ = Workspace.ScanAsync();
    }

    private bool _refreshPending;
    private Control? _root;

    /// <summary>Whether the page is on screen. A hidden page is refreshed by <see cref="OnShown"/> when it is opened.</summary>
    private bool OnScreen => _root is { IsEffectivelyVisible: true } root && TopLevel.GetTopLevel(root) is not null;

    /// <summary>
    /// SessionChanged fires constantly while an agent streams. The page rebuilds every card (each reads the usage ledger) and the
    /// providers list (each row reads the secure store), so it refreshes at most once a second, and not at all while hidden.
    /// </summary>
    private void RefreshSoon()
    {
        if (_refreshPending || !OnScreen) return;
        _refreshPending = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _refreshPending = false; if (OnScreen) Refresh(); }, TimeSpan.FromSeconds(1));
    }

    private void Refresh()
    {
        using var perfTiming = PerfDiagnostics.Time("agents.refresh");
        if (_scan is not null) { _scan.IsEnabled = !Workspace.Scanning; ToolTip.SetTip(_scan, Workspace.Scanning ? "Scanning..." : "Look for newly installed agents and check them"); }
        RefreshAgents();
        RefreshRouting();
        RefreshTeams();
        RefreshDetected();
        RefreshProviders();
    }

    private (string, Tone) Look(AgentStatus status) => status switch
    {
        AgentStatus.Supported => ("Ready", Tone.Success),
        AgentStatus.Available => (Workspace.Scanning ? "Checking..." : "Installed", Tone.Info),
        AgentStatus.AuthRequired => ("Sign-in required", Tone.Warning),
        AgentStatus.Broken => ("Not working", Tone.Danger),
        AgentStatus.PlatformUnsupported => ("Not available on this system", Tone.Neutral),
        AgentStatus.DetectedUnsupported => ("Detected, cannot drive", Tone.Neutral),
        _ => ("Not installed", Tone.Neutral),
    };

    private void RefreshAgents()
    {
        _agents.Children.Clear();
        _optionalAgents.Children.Clear();
        // What is on this computer comes first, then the featured order. A fixed order put three "Not installed" cards above the
        // one agent that was actually installed, so the page answered "what do I have?" with a shopping list.
        int Featured(string id) => Array.IndexOf(FeaturedAgents, id) is var index && index >= 0 ? index : FeaturedAgents.Length;
        bool Present(string id) => (Workspace.Scan?.Items.FirstOrDefault(scan => scan.Id == id)?.Status ?? AgentStatus.Unknown)
            is AgentStatus.Supported or AgentStatus.Available or AgentStatus.AuthRequired or AgentStatus.Broken or AgentStatus.SetupNeeded or AgentStatus.DetectedUnsupported;
        foreach (var adapter in Workspace.Core.Registry.Adapters.Where(adapter => adapter is not ProviderAdapter)
            .OrderBy(adapter => Present(adapter.Id) ? 0 : 1).ThenBy(adapter => Featured(adapter.Id)))
        {
            var item = Workspace.Scan?.Items.FirstOrDefault(scan => scan.Id == adapter.Id);
            var status = item?.Status ?? AgentStatus.Unknown;
            var auth = Workspace.Auth.GetValueOrDefault(adapter.Id);
            var readiness = Workspace.Readiness(adapter.Id);
            var busy = Workspace.AgentBusy.Contains(adapter.Id);
            var options = Workspace.Settings.AgentOptions.GetValueOrDefault(adapter.Id) ?? new AgentOptions();
            var enabled = Workspace.Settings.EnabledAgents.Contains(adapter.Id);
            var installed = status is AgentStatus.Supported or AgentStatus.Available or AgentStatus.AuthRequired or AgentStatus.Broken;
            var configured = enabled || Workspace.Settings.AgentOptions.ContainsKey(adapter.Id);
            // An agent that is not on this computer is not listed as if it were part of the app, even if it was switched on once; the scan decides.
            if (!installed && (!configured || Workspace.Scan is not null && status == AgentStatus.NotInstalled && !FeaturedAgents.Contains(adapter.Id)))
            {
                if (!FeaturedAgents.Contains(adapter.Id)) continue;
                var setup = adapter.Setup;
                Control? action = status == AgentStatus.PlatformUnsupported ? null : readiness == AgentReadiness.NotInstalled
                    ? setup.CanInstall ? Kit.Button("Install", () => _ = InstallAsync(adapter), "primary", Icons.Download)
                    : Uri.TryCreate(setup.OfficialUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                        ? Kit.Button("Official setup", () => _ = ManualInstallAsync(adapter), "subtle", Icons.External) : null
                    : Kit.Button("Check availability", () => _ = Workspace.ScanAsync(), "subtle", Icons.Refresh);
                _optionalAgents.Children.Add(Kit.Card(Kit.Row(10, Kit.Avatar(adapter.Name, 28),
                    Kit.Column(3, Kit.Row(8, Kit.Text(adapter.Name, "body"),
                            RecommendedBadge(adapter.Id) is { } recommended ? Kit.Badge(recommended, Tone.Info) : null),
                        Kit.Text(Look(status).Item1, "caption")), action), 10));
                continue;
            }
            var provenReady = readiness == AgentReadiness.InstalledReady && Workspace.Core.Registry.HasSuccessfulRun(adapter.Id);
            var signInUnchecked = !provenReady && status == AgentStatus.Supported && (auth is null || auth.State == AuthState.Unknown);
            // Two different facts, two different words. Until the scan answers, the card is still checking and may say so; once it has
            // answered and the account was never asked about, the honest word is that the sign-in was not checked.
            if (signInUnchecked) readiness = UncheckedReadiness(Workspace.Scan is not null && !Workspace.Scanning);
            var discovery = Workspace.Core.Models.Cached(adapter.Id);
            var (effectiveModel, _) = ModelSelection.Resolve(options.Model, options.CustomModel, discovery);
            var configuration = ModelSelection.Configure(adapter, effectiveModel, options.GetEffort(options.ProviderId, options.Model), discovery?.Models ?? []);
            var modelInfo = adapter is AntigravityAdapter && discovery is not null
                ? discovery.Models.FirstOrDefault(model => model.Id == configuration.Model) : null;
            var modelName = modelInfo is null ? effectiveModel ?? "Auto" : ModelPicker.DisplayName(modelInfo);
            if (modelInfo?.DefaultEffort is { } effort) modelName += " · " + ModelPicker.EffortText(effort);
            var privacy = adapter.PrivacyFor(effectiveModel);
            var health = Workspace.Core.Registry.Health(adapter.Id);
            var id = adapter.Id;

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
            top.Children.Add(Kit.Avatar(adapter.Name, 36));
            var readinessTone = readiness switch
            {
                AgentReadiness.InstalledReady => Tone.Success,
                AgentReadiness.InstalledAuthRequired => Tone.Warning,
                AgentReadiness.InstalledBroken => Tone.Danger,
                AgentReadiness.Checking or AgentReadiness.SignInNotChecked => Tone.Info,
                _ => Tone.Neutral,
            };
            // A long name and two chips do not fit on one line at 720: the row cut the status chip in half. The chips wrap under
            // the name instead, so what the card says about an agent is never clipped.
            var versionText = item?.Version is { Length: > 0 } found ? "Version " + found : "Version not reported";
            var signInText = provenReady ? "Signed in: a run succeeded" : AgentReadinessText.Auth(auth);
            var nameAndChips = Kit.Wrap(Kit.Text(adapter.Name, "subtitle"), adapter.Stability == AdapterStability.Beta ? Kit.Badge("Still in beta", Tone.Info) : null,
                    StatusBadge(busy, readiness, installed, status, readinessTone, versionText, signInText));
            foreach (var child in nameAndChips.Children)
            {
                child.Margin = new Thickness(0, 0, 8, 0);
                // A chip is a short label: it moves to its own line rather than breaking a word in half.
                foreach (var label in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(child).OfType<TextBlock>())
                    label.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
            }
            var title = Kit.Column(2, nameAndChips,
                Kit.Text($"{adapter.Provider} · {adapter.Description}", "small"));
            Grid.SetColumn(title, 1);
            top.Children.Add(title);
            var toggle = new ToggleSwitch { IsChecked = enabled, IsEnabled = installed || enabled, OnContent = "Enabled", OffContent = "Off" };
            AutomationProperties.SetName(toggle, $"Enable {adapter.Name}");
            toggle.IsCheckedChanged += (_, _) =>
            {
                Workspace.Settings.EnabledAgents.RemoveAll(existing => existing == id);
                if (toggle.IsChecked == true) Workspace.Settings.EnabledAgents.Add(id);
                Workspace.SaveSettings();
            };
            Grid.SetColumn(toggle, 2);
            top.Children.Add(toggle);

            var privacyBadge = privacy switch
            {
                PrivacyKind.Local => Kit.Badge("Runs on this computer", Tone.Success, Icons.Computer),
                PrivacyKind.Mixed => Kit.Badge("Local or cloud, depending on the model", Tone.Warning, Icons.Cloud),
                PrivacyKind.Cloud => Kit.Badge("Cloud: " + adapter.DataDestination(effectiveModel), Tone.Neutral, Icons.Cloud),
                _ => Kit.Badge("Data location unknown", Tone.Warning, Icons.Alert),
            };
            var authTone = auth?.State switch { AuthState.SignedIn or AuthState.NotRequired => Tone.Success, AuthState.SignedOut or AuthState.Unusable => Tone.Warning, _ => Tone.Neutral };
            var authText = provenReady ? "This service answered" :
                AgentReadinessText.Auth(auth) + (auth is { State: AuthState.SignedIn, Identity.Length: > 0 } ? " · " + auth.Identity : "");
            if (provenReady) authTone = Tone.Success;
            // The status word on the card already says Not installed or Not for this system, so the facts row does not say it a second time.
            // Version and sign-in are two values on every row, not prose inside a description: a verdict with nothing beside it
            // is what let a card say Ready all night while every run failed.
            // The facts row carries the sign-in value on every card, except where the card's own status word already says exactly
            // those words: that happens in the unchecked state, and one fact gets one word, on the line a person reads first.
            var signInSaidAbove = (busy ? "Checking" : StatusWord(readiness, installed, status)) == signInText;
            var facts = Kit.Wrap(
                // No "Installed" badge: the card's own status word already says Ready or Needs sign-in, and one fact gets one word.
                Kit.Badge(versionText, item?.Version is { Length: > 0 } ? Tone.Neutral : Tone.Warning),
                signInSaidAbove ? null : Kit.Badge(signInText, installed ? authTone : Tone.Neutral),
                installed ? Kit.Badge("Model: " + modelName, Tone.Neutral) : null,
                installed ? Kit.Badge(ModelCountText(adapter, discovery), Tone.Neutral) : null,
                privacyBadge,
                !adapter.CanWriteFiles ? Kit.Badge("Text only - cannot open or edit files", Tone.Info)
                    : adapter is Trex.Core.Agents.OllamaAdapter ? Kit.Badge("Edits files with tool-capable models - no commands", Tone.Info) : null);
            // What this agent can do lives here, on the agent, behind the card's own disclosure. It used to be pasted into
            // the answer area as the detail of the run's first event, where it filled the space an answer should take.
            var capabilityBlock = Kit.Column(6, Kit.Text("What this agent can do", "caption"),
                Kit.Selectable(Trex.Core.Agents.AgentNativeCapabilities.For(adapter).Summary, "caption"));
            // A card is never squeezed below the width its own text needs: the panel gives way instead, and the page never shrinks
            // until words break mid-word.
            var detail = Kit.Column(10, top);
            detail.MinWidth = 300;
            if (auth is { State: AuthState.SignedOut or AuthState.Unknown or AuthState.Unusable, Detail.Length: > 0 }) detail.Children.Add(Kit.Text(auth.Detail, "small"));
            else if (item?.Detail is { Length: > 0 } reason && ShowsReasonLine(installed, status)) detail.Children.Add(Kit.Text(reason, "small"));
            if (ShowsHealthRow(installed, health.Healthy))
            {
                var tryAgain = Kit.Button("Try again", () => { Workspace.Core.Registry.ResetHealth(id); Refresh(); }, "link");
                // The warning badge names what happened: only runs that failed pause the agent. A check that failed or a
                // state the agent reported is a different claim, and the status word on the card already names it.
                detail.Children.Add(HealthBadgeText(Workspace.Core.Registry.RecentlyFailed(id)) is { } badgeText
                    ? Kit.Row(8, Kit.Badge(badgeText, Tone.Warning), Kit.Text(health.Reason, "small"), tryAgain)
                    : Kit.Row(8, Kit.Text(health.Reason, "small"), tryAgain));
            }
            detail.Children.Add(Actions(adapter, readiness, auth, discovery, installed, busy));
            // One status word on the card; the badges behind it stay one click away.
            if (installed) detail.Children.Add(_sections.Build(adapter.Id, "Models, usage and advanced settings", Kit.Column(10, facts, capabilityBlock, UsageRow(adapter), AgentOptionsEditor(adapter, options, discovery))));
            else detail.Children.Add(_sections.Build(adapter.Id, "Details", Kit.Column(10, facts, capabilityBlock)));
            _agents.Children.Add(Kit.Card(detail));
        }
        if (_optionalAgents.Children.Count > 0)
        {
            _optionalAgents.Children.Insert(0, Kit.Text(InstallOneLine, "small"));
            _optionalAgents.Children.Insert(0, Kit.Text("Optional agent setup", "subtitle"));
        }
        if (_agents.Children.Count == 0) _agents.Children.Add(Kit.Text("No AI found on this computer yet.", "caption"));
    }

    /// <summary>
    /// <summary>The status word, carrying the two values it was decided from, so the verdict can be checked against them.</summary>
    private static Control StatusBadge(bool busy, AgentReadiness readiness, bool installed, AgentStatus status, Tone tone, string versionText, string signInText)
    {
        var badge = Kit.Badge(busy ? "Checking" : StatusWord(readiness, installed, status), busy ? Tone.Info : tone);
        ToolTip.SetTip(badge, $"Rests on {versionText.ToLowerInvariant()} and {signInText.ToLowerInvariant()}.");
        return badge;
    }

    /// The one word a card leads with. Ready, Needs sign-in, Not installed, Not for this system and Not working mean the
    /// same thing on every card and in every other surface; the detail lives behind the card's expander.
    /// </summary>
    internal static string StatusWord(AgentReadiness readiness, bool installed, AgentStatus status) => readiness switch
    {
        AgentReadiness.InstalledReady => "Ready",
        AgentReadiness.InstalledAuthRequired => "Needs sign-in",
        AgentReadiness.InstalledBroken => "Not working",
        AgentReadiness.Checking => "Checking",
        // The scan has answered and nobody asked the provider about the account, so the card may not claim either answer: "Needs
        // sign-in" is a fact about a check that found a sign-out, and this is the state where the check was never made.
        AgentReadiness.SignInNotChecked => "Sign-in not checked",
        AgentReadiness.NotInstalled when status == AgentStatus.SetupNeeded => "Setup needed",
        _ => status == AgentStatus.PlatformUnsupported ? "Not for this system" : "Not installed",
    };

    /// <summary>
    /// The word a card may use about an account nobody has asked the provider about. Two facts live here and the card may only say the
    /// one it can prove: before the scan answers it is still checking, and only after the answer is the sign-in a fact that was never
    /// checked. The busy badge also reads "Checking", but it means work is running, which is why this one is named for its fact.
    /// </summary>
    internal static AgentReadiness UncheckedReadiness(bool scanAnswered) =>
        scanAnswered ? AgentReadiness.SignInNotChecked : AgentReadiness.Checking;

    /// <summary>"Recommended" on the one agent we point a first-time user at, and nothing on the rest.</summary>
    /// <summary>An adapter that is not installed already says so on the status line and offers Install, so a sentence
    /// underneath repeating it is the same fact twice. The reason line is kept for states that name an action.</summary>
    internal static bool ShowsReasonLine(bool installed, AgentStatus status) =>
        installed && status is not (AgentStatus.Supported or AgentStatus.Available);

    /// <summary>A tool that was never installed has no runs to have failed, so the card makes no health claim about it:
    /// the status line says not installed and the card offers Install. The warning row is for tools that ran.</summary>
    /// <summary>The warning badge, or null when no run has failed. "Paused after errors" is a claim about runs, so a
    /// tool that was only checked, or that reported a state, gets the reason and Try again without the badge.</summary>
    internal static string? HealthBadgeText(bool runsFailed) => runsFailed ? "Paused after errors" : null;

    internal static bool ShowsHealthRow(bool installed, bool healthy) => installed && !healthy;

    internal static string? RecommendedBadge(string agentId) => agentId == RecommendedAgent ? "Recommended" : null;

    private static string ModelCountText(IAgentAdapter adapter, ModelDiscovery? discovery) => discovery?.Status switch
    {
        ModelDiscoveryStatus.Ok => ModelPicker.StatusText(discovery, false, modelCount: ModelPicker.ModelCount(adapter, discovery.Models)),
        ModelDiscoveryStatus.Empty => "No models yet",
        ModelDiscoveryStatus.Unavailable => "Model list not offered",
        ModelDiscoveryStatus.Failed => "Model list not loaded",
        _ => "Models not checked",
    };

    /// <summary>Only the actions that apply to this agent right now.</summary>
    private Control Actions(IAgentAdapter adapter, AgentReadiness readiness, AuthCheck? auth, ModelDiscovery? discovery, bool installed, bool busy)
    {
        var setup = adapter.Setup;
        var id = adapter.Id;
        var row = new WrapPanel();
        void Add(Button button) { button.IsEnabled = !busy; button.Margin = new Thickness(0, 0, 8, 6); row.Children.Add(button); }
        if (readiness == AgentReadiness.NotInstalled)
        {
            Add(setup.CanInstall ? Kit.Button("Install", () => _ = InstallAsync(adapter), "primary", Icons.Download) : Kit.Button("Install manually", () => _ = ManualInstallAsync(adapter), "primary", Icons.External));
            if (setup.CanInstall) Add(Kit.Button("Setup instructions", () => _ = ManualInstallAsync(adapter), "subtle", Icons.External));
        }
        if (installed && setup.CanSignIn && (auth?.State == AuthState.SignedOut || readiness == AgentReadiness.InstalledAuthRequired))
            Add(Kit.Button("Sign in", () => _ = SignInAsync(adapter), readiness == AgentReadiness.InstalledAuthRequired ? "primary" : "", Icons.Shield));
        if (installed && Workspace.Core.AgentUpdates.Known(Workspace.Core.Registry.DetectionForRun(id)) is { } update)
            Add(Kit.Button("Update to " + update.Latest, () => _ = UpdateAsync(adapter, update), "", Icons.Download, "The newest models can need the newer version."));
        // Check sign-in and Test connection run the same test, so a card shows one of them, never both.
        var checkSignIn = installed && ShowsCheckSignIn(adapter.PassiveAuthCheck, auth?.State);
        if (checkSignIn)
            Add(Kit.Button("Check sign-in", () => _ = TestAsync(adapter), "subtle", Icons.Refresh));
        if (installed && adapter is ClaudeCodeAdapter claude)
            Add(Kit.Button("Long-lived token", () => _ = ClaudeTokenAsync(claude), "subtle", Icons.Shield, "Long-lived token, the key that stays signed in once you make it."));
        if (installed && !checkSignIn) Add(Kit.Button("Test connection", () => _ = TestAsync(adapter), "subtle", Icons.Refresh, "Checks the version and sign-in. Uses no model quota."));
        if (installed && discovery?.Status is not ModelDiscoveryStatus.Unavailable)
            Add(Kit.Button("Refresh models", () => _ = Workspace.RefreshModelsAsync(id), "subtle", Icons.Refresh));
        // A card that was never installed offers its two moves - Install (or Install manually) and Setup instructions - and the page's own
        // Scan again is the one rescan on the screen. A third button in the card's row made the first move ambiguous.
        if (readiness is AgentReadiness.InstalledBroken)
            Add(Kit.Button("Scan again", () => _ = Workspace.ScanAsync(), "subtle", Icons.Refresh));
        return row;
    }

    /// <summary>
    /// Only a card whose detection actually failed offers to retry it. A program that was never installed is not a failed detection: the
    /// card's Install (or Install manually) and Setup instructions are the two moves it offers, and a person who installed the program
    /// themselves gets the page's Scan again. A third button of equal weight next to Install made the first move ambiguous.
    /// </summary>
    internal static bool ShowsRetryDetection(AgentReadiness readiness) => readiness == AgentReadiness.InstalledBroken;

    private async Task UpdateAsync(IAgentAdapter adapter, AgentUpdate update)
    {
        var body = Kit.Column(8,
            Kit.SettingRow("Version", null, Kit.Text($"{update.Installed} now, {update.Latest} after", "body")),
            Kit.SettingRow("Size", null, Kit.Text(update.Size?.Describe() is { Length: > 0 } size ? size : adapter.Setup.SizeHint, "small")),
            Kit.SettingRow("Command", null, Kit.Selectable(AgentUpdates.CommandText(adapter, Workspace.Core.Registry.DetectionForRun(adapter.Id)), "small")),
            Kit.Text("This is the agent's own update command. Work it is doing now, also in other windows, can be interrupted.", "small"));
        if (await Window.Dialogs.ShowAsync($"Update {adapter.Name}?", body, ["Update", "Cancel"]) != 0) return;
        Window.Toast($"Updating {adapter.Name}", "This can take a few minutes.", ToastKind.Info);
        await Workspace.UpdateAgentAsync(adapter.Id);
    }

    private async Task InstallAsync(IAgentAdapter adapter)
    {
        var plan = Workspace.Core.Installer.Plan(adapter);
        var setup = adapter.Setup;
        // The size as published now; the one written in T-Rex only when the registry does not answer.
        var published = setup.NpmPackage is { } package ? await Task.Run(() => Trex.Core.Downloads.NpmRegistry.SizeAsync(package, CancellationToken.None)) : null;
        var body = Kit.Column(8,
            Kit.SettingRow("Agent", null, Kit.Text($"{adapter.Name} ({adapter.Provider})", "body")),
            Kit.SettingRow("Source", null, Kit.Text($"Installed from {adapter.Provider}'s official package", "body")),
            Kit.SettingRow("What will be installed", null, Kit.Text(setup.WhatGetsInstalled, "small")),
            Kit.SettingRow("Size", null, Kit.Text(published?.Describe() is { Length: > 0 } size ? size : setup.SizeHint.Length > 0 ? setup.SizeHint : "not published", "small")),
            Kit.SettingRow("Administrator rights", null, Kit.Text(setup.AdminNote, "small")),
            Kit.SettingRow("Account and data", null, Kit.Text(setup.AccountNote, "small")),
            Kit.Text(plan.Possible ? "T-Rex will install it for you." : plan.Reason, "small"),
            Kit.Button("Official instructions", () => Workspace.Core.Platform.OpenUrl(new Uri(setup.OfficialUrl)), "link", Icons.External));
        if (!plan.Possible)
        {
            var choice = await Window.Dialogs.ShowAsync($"Install {adapter.Name}", body, ["Open Node.js download", "Close"]);
            if (choice == 0) Workspace.Core.Platform.OpenUrl(new Uri(AgentInstaller.NodeDownloadUrl));
            return;
        }
        if (await Window.Dialogs.ShowAsync($"Install {adapter.Name}?", body, ["Install", "Cancel"]) != 0) return;
        Window.Toast($"Installing {adapter.Name}", "This can take a few minutes.", ToastKind.Info);
        if (await Workspace.InstallAgentAsync(adapter.Id) && setup.CanSignIn) await SignInAsync(adapter);
    }

    /// <summary>Deletes a team after the user confirms, as every other destructive control asks first.</summary>
    private async Task DeleteTeamAsync(AgentTeam team)
    {
        var (title, message) = DeleteTeamText(team.Name, Workspace.Settings.ActiveTeam == team.Id);
        if (!await Window.ConfirmAsync(title, message, "Delete", "Cancel")) return;
        Workspace.Settings.Teams.Remove(team);
        if (Workspace.Settings.ActiveTeam == team.Id) Workspace.Settings.ActiveTeam = "";
        Workspace.SaveSettings();
        RefreshTeams();
    }

    internal static (string Title, string Message) DeleteTeamText(string name, bool active) =>
        ($"Delete team {name}?", "Its agents, leader and settings are deleted and cannot be restored."
            + (active ? " It is the team in use, so the next request runs without a team." : ""));

    private async Task ManualInstallAsync(IAgentAdapter adapter)
    {
        var setup = adapter.Setup;
        var recorded = setup.ManualCommands.GetValueOrDefault(Workspace.Core.Platform.Os);
        var command = recorded ?? "See the official instructions.";
        var body = Kit.Column(8,
            Kit.Text($"These are {adapter.Provider}'s official instructions. " + (setup.CanInstall ? "T-Rex can also install it for you with the Install button." : "T-Rex does not run this installer for you."), "body"),
            Kit.SettingRow("What gets installed", null, Kit.Text(setup.WhatGetsInstalled, "small")),
            Kit.SettingRow("Administrator rights", null, Kit.Text(setup.AdminNote, "small")),
            Kit.SettingRow("Account and data", null, Kit.Text(setup.AccountNote, "small")),
            Kit.Text("Official command for this system:", "small"),
            Kit.Card(Kit.Text(command, "small"), 10),
            Kit.Text("After installing, come back and press Scan again.", "caption"));
        // Without a recorded command there is nothing to copy: the sentence above must not end up in a terminal.
        var choice = await Window.Dialogs.ShowAsync($"Install {adapter.Name}", body, ManualInstallButtons(recorded is not null));
        if (choice == 0) Workspace.Core.Platform.OpenUrl(new Uri(setup.OfficialUrl));
        else if (choice == 1 && recorded is not null) await Window.CopyAsync(recorded);
    }

    internal static string[] ManualInstallButtons(bool hasCommand) =>
        hasCommand ? ["Open official page", "Copy command", "Close"] : ["Open official page", "Close"];

    private async Task SignInAsync(IAgentAdapter adapter)
    {
        var setup = adapter.Setup;
        var body = Kit.Column(8,
            Kit.Text(setup.LoginInstructions, "body"),
            Kit.Text(adapter.PassiveAuthCheck ? "T-Rex notices when you are signed in." : "When you are done, press Check sign-in on the agent card.", "small"),
            setup.LoginDocsUrl.Length > 0 ? Kit.Button("About signing in", () => Workspace.Core.Platform.OpenUrl(new Uri(setup.LoginDocsUrl)), "link", Icons.External) : null);
        if (await Window.Dialogs.ShowAsync($"Sign in to {adapter.Name}", body, ["Open sign-in", "Cancel"]) != 0) return;
        await Workspace.StartSignInAsync(adapter.Id);
    }

    private async Task TestAsync(IAgentAdapter adapter)
    {
        Workspace.Core.Registry.ResetHealth(adapter.Id);
        await Workspace.Core.Registry.CheckHealthAsync(adapter.Id, CancellationToken.None);
        await Workspace.ScanAsync();
        await Workspace.CheckAgentAsync(adapter.Id, true);
        var readiness = Workspace.Readiness(adapter.Id);
        var auth = Workspace.Auth.GetValueOrDefault(adapter.Id);
        Window.Toast($"{adapter.Name}: {AgentReadinessText.Label(readiness)}", AgentReadinessText.Auth(auth) + (auth?.Detail is { Length: > 0 } detail ? ". " + detail : ""),
            readiness == AgentReadiness.InstalledReady ? ToastKind.Success : ToastKind.Info);
        Refresh();
    }

    private Control AgentOptionsEditor(IAgentAdapter adapter, AgentOptions options, ModelDiscovery? discovery)
    {
        var id = adapter.Id;
        var column = Kit.Column(6,
            Kit.SettingRow("Model settings", ModelPicker.StatusText(discovery, Workspace.IsRefreshingModels(id),
                Workspace.Auth.GetValueOrDefault(id), modelCount: ModelPicker.ModelCount(adapter, discovery?.Models ?? [])),
                Kit.Button("Choose model", () => _ = ModelPicker.ShowAsync(Window, Workspace, [adapter], null), "subtle")));
        if (adapter.CanWriteFiles)
        {
            var toggle = new ToggleSwitch { IsChecked = options.AllowWrites, OnContent = "Yes", OffContent = "Read-only" };
            toggle.IsCheckedChanged += (_, _) =>
            {
                var current = Workspace.ModelOptions(id, null);
                current.AllowWrites = toggle.IsChecked == true;
                Workspace.Settings.AgentOptions[id] = current;
                Workspace.SaveSettings();
            };
            column.Children.Add(Kit.SettingRow("Can change files", CanChangeFilesHelp, toggle));
        }
        return column;
    }

    /// <summary>What the per-agent "Can change files" switch does when it is off (see AgentInvocation.WritesSwitchedOff).</summary>
    internal const string CanChangeFilesHelp =
        "Off: T-Rex gives this agent no tasks that change files and starts it in its own read-only mode, so its edits are refused.";

    /// <summary>The unified usage and quota panel: the same component for every provider.</summary>
    private Control UsageRow(IAgentAdapter adapter)
    {
        var id = adapter.Id;
        var measured = Trex.Core.Sessions.UsageLedger.For(Workspace.Core.Sessions, id, adapter.Name, Workspace.Session);
        static string Counts(UsageReport? report) => report is null || report.InputTokens is null && report.OutputTokens is null
            ? "tokens not reported" : $"{(report.InputTokens?.ToString("N0") ?? "?")} in · {(report.OutputTokens?.ToString("N0") ?? "?")} out"
                + (report.CostUsd is { } cost ? $" · ${cost:0.####} reported cost" : "");
        var local = new List<(string, string)>
        {
            ("Current request", Counts(measured.Current)),
            ("Today", Counts(measured.Today) + $" · {measured.RequestsToday} sessions"),
            ("Past 7 days", Counts(measured.SevenDays) + $" · {measured.RequestsSevenDays} sessions"),
        };
        if (measured.UnreportedRequestsSevenDays > 0) local.Add(("Note", $"{measured.UnreportedRequestsSevenDays} sessions did not report token counts."));
        var canReport = adapter is IAccountUsageSource;
        var reason = adapter is OllamaAdapter ? "Local models have no remote allowance, so there is no limit to show." : "This provider does not expose its limits to T-Rex.";
        return UsagePanel.Build(adapter.Name, canReport ? Workspace.AccountUsage.GetValueOrDefault(id) : null, local, canReport ? () => _ = RefreshUsageAsync(id) : null, canReport, reason);
    }

    private async Task RefreshUsageAsync(string id)
    {
        await Workspace.RefreshAccountUsageAsync(id);
        Refresh();
    }

    public static string CapabilityText(Capability capability) => capability switch
    {
        Capability.ReadFiles => "Reads files",
        Capability.WriteFiles => "Edits files",
        Capability.RunCommands => "Runs commands",
        Capability.WebResearch => "Web research",
        Capability.Browser => "Browser",
        Capability.CodeReview => "Code review",
        Capability.Testing => "Testing",
        Capability.Planning => "Planning",
        Capability.Debugging => "Debugging",
        Capability.Mcp => "Connected tools",
        Capability.Images => "Images",
        Capability.Documents => "Documents",
        Capability.Skills => "Skills",
        _ => capability.ToString(),
    };

    private void RefreshRouting()
    {
        _routing.Children.Clear();
        var group = Guid.NewGuid().ToString("N");
        var presets = Kit.Column(6);
        foreach (var preset in Enum.GetValues<RoutingPreset>().Where(item => item != RoutingPreset.Custom))
        {
            var radio = new RadioButton { GroupName = group, IsChecked = Workspace.Settings.Routing == preset, Content = Kit.Column(0, Kit.Text(Router.Title(preset), "body"), Kit.Text(Router.Describe(preset), "caption")) };
            var value = preset;
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) { Workspace.Settings.Routing = value; Workspace.SaveSettings(); } };
            AutomationProperties.SetName(radio, Router.Title(preset));
            presets.Children.Add(radio);
        }
        var leaders = new List<(string, string)> { ("auto", "Automatic") };
        leaders.AddRange(Workspace.Core.Registry.Adapters.Where(adapter => adapter is not ProviderAdapter && adapter.Capabilities.Contains(Capability.Planning)).Select(adapter => (adapter.Id, adapter.Name)));
        var leader = Kit.SettingRow("Primary Leader", "Plans, assigns and reviews. Automatic picks a suitable agent that holds no backup role. Choosing an agent that holds a backup role moves it to Leader.",
            Kit.Combo(leaders, Workspace.Settings.Leader, value =>
            {
                if (value == "auto") OrchestrationRoles.ClearLeader(Workspace.Settings); else OrchestrationRoles.SetLeader(Workspace.Settings, value);
                Workspace.SaveSettings();
                Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRouting);
            }));
        var backups = new List<(string, string)> { ("", "None") };
        backups.AddRange(leaders.Skip(1).Where(item => !OrchestrationRoles.IsLeader(Workspace.Settings, item.Item1)));
        var backupAgent = Kit.SettingRow("Backup Leader", "Works as a normal worker while the Primary Leader is healthy. If the Leader genuinely fails, it is promoted, reads the saved progress and continues; completed tasks are not redone.",
            Kit.Combo(backups, Workspace.Settings.BackupAgent, value =>
            {
                if (value.Length == 0) OrchestrationRoles.ClearBackup(Workspace.Settings);
                else if (!OrchestrationRoles.SetBackupLeader(Workspace.Settings, value)) return;
                Workspace.SaveSettings();
                Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRouting);
            }));
        var backupSwitch = Kit.Toggle("Enable Backup Agent", Workspace.Settings.BackupEnabled, on => { Workspace.Settings.BackupEnabled = on; Workspace.SaveSettings(); });
        backupSwitch.Name = "BackupEnabledSwitch";
        var backupEnabled = Kit.SettingRow("Enable Backup Agent — automatically take over if the Leader fails",
            "On: when the Primary Leader fails (not when it is only slow or cancelled), the Backup Leader becomes Leader and its own worker tasks move to the Backup Worker. Off: the Backup Leader is never promoted and works as a normal worker; any other ready planner may take over.",
            backupSwitch);
        // Backup Workers: any number, in a prioritized fallback order (#1 is tried first, then #2, ...).
        var workerList = Kit.Column(4);
        void RebuildWorkers()
        {
            workerList.Children.Clear();
            var ordered = OrchestrationRoles.WorkerList(Workspace.Settings).ToList();
            var candidates = Workspace.Core.Registry.Adapters.Where(adapter => adapter is not ProviderAdapter && !OrchestrationRoles.IsLeader(Workspace.Settings, adapter.Id))
                .OrderBy(adapter => { var index = ordered.FindIndex(id => id.Equals(adapter.Id, StringComparison.OrdinalIgnoreCase)); return index < 0 ? int.MaxValue : index; }).ToList();
            foreach (var adapter in candidates)
            {
                var id = adapter.Id;
                var rank = ordered.FindIndex(item => item.Equals(id, StringComparison.OrdinalIgnoreCase));
                var box = new CheckBox { IsChecked = rank >= 0, Content = adapter.Name + (rank >= 0 ? $"  (priority #{rank + 1})" : "") };
                AutomationProperties.SetName(box, "Backup Worker: " + adapter.Name);
                box.IsCheckedChanged += (_, _) =>
                {
                    if ((box.IsChecked == true) == OrchestrationRoles.IsBackupWorker(Workspace.Settings, id)) return;
                    if (!OrchestrationRoles.ToggleBackupWorker(Workspace.Settings, id)) return;
                    Workspace.SaveSettings();
                    Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRouting);
                };
                var row = Kit.Row(6, box);
                if (rank >= 0)
                {
                    row.Children.Add(Kit.IconButton(Icons.ChevronUp, "Try earlier", () => { OrchestrationRoles.MoveBackupWorker(Workspace.Settings, id, -1); Workspace.SaveSettings(); Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRouting); }));
                    row.Children.Add(Kit.IconButton(Icons.ChevronDown, "Try later", () => { OrchestrationRoles.MoveBackupWorker(Workspace.Settings, id, 1); Workspace.SaveSettings(); Avalonia.Threading.Dispatcher.UIThread.Post(RefreshRouting); }));
                }
                workerList.Children.Add(row);
            }
        }
        RebuildWorkers();
        var backupWorker = Kit.SettingRow("Backup Workers (any number, in priority order)", "Wait in reserve and receive no tasks while the team is healthy. When a worker fails (quota, sign-in, crash), Backup Worker #1 takes the task, then #2, and so on. Never become Leader. Only one Primary Leader and one Backup Leader are allowed.",
            workerList);
        var workerSwitch = Kit.Toggle("Enable Backup Worker", Workspace.Settings.BackupWorkerEnabled, on => { Workspace.Settings.BackupWorkerEnabled = on; Workspace.SaveSettings(); });
        workerSwitch.Name = "BackupWorkerEnabledSwitch";
        var workerEnabled = Kit.SettingRow("Enable Backup Worker — automatically replace a failed worker",
            "On: a failed worker's unfinished task moves to the Backup Worker first. Off: the Backup Worker works as a normal worker and failed tasks move to any other ready agent.",
            workerSwitch);

        var advanced = Kit.Column(6);
        var order = new TextBox { Text = string.Join(", ", Workspace.Settings.QualityOrder), MinWidth = 320 };
        var unknownIds = Kit.Text("", "small", "WarningBrush");
        unknownIds.IsVisible = false;
        order.LostFocus += (_, _) =>
        {
            var (known, unknown) = SplitQualityOrder(order.Text ?? "", Workspace.Core.Registry.Adapters.Select(adapter => adapter.Id));
            // Only ids of agents T-Rex knows are saved; anything else is named so the user can fix it.
            Workspace.Settings.QualityOrder = known;
            Workspace.SaveSettings();
            unknownIds.Text = unknown.Count == 0 ? "" : "Not saved, no agent has this id: " + string.Join(", ", unknown);
            unknownIds.IsVisible = unknown.Count > 0;
        };
        advanced.Children.Add(Kit.SettingRow("Best-quality order", "Agent ids, best first. This is your preference; T-Rex does not rank agents itself.", Kit.Column(4, order, unknownIds)));
        var parallel = new NumericUpDown { Minimum = 1, Maximum = 8, Value = Workspace.Settings.MaxParallelTasks, Width = 140, FormatString = "0" };
        parallel.ValueChanged += (_, _) => { Workspace.Settings.MaxParallelTasks = (int)(parallel.Value ?? 3); Workspace.SaveSettings(); };
        advanced.Children.Add(Kit.SettingRow("Tasks at the same time", "Limit for independent tasks. Shared workspace writes run in order.", parallel));
        var timeout = new NumericUpDown { Minimum = 2, Maximum = 120, Value = Workspace.Settings.AgentTimeoutMinutes, Width = 140, FormatString = "0" };
        timeout.ValueChanged += (_, _) => { Workspace.Settings.AgentTimeoutMinutes = (int)(timeout.Value ?? 15); Workspace.SaveSettings(); };
        advanced.Children.Add(Kit.SettingRow("Time limit per agent step (minutes)", "An agent that runs longer is stopped.", timeout));

        _routing.Children.Add(Kit.Card(Kit.Column(10, presets, Kit.Divider(), leader, backupAgent, backupEnabled, backupWorker, workerEnabled, new Expander { Header = "Advanced", Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch })));
    }

    private void RefreshTeams()
    {
        _teams.Children.Clear();
        foreach (var team in Workspace.Settings.Teams)
        {
            var agents = team.Agents.Count == 0 ? Workspace.Settings.EnabledAgents : team.Agents;
            var available = agents.Count(id => Workspace.Scan?.Items.FirstOrDefault(item => item.Id == id)?.Status == AgentStatus.Supported);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(Kit.Column(4,
                Kit.Row(8, Kit.Text(team.Name, "body"), Workspace.Settings.ActiveTeam == team.Id ? Kit.Badge("In use", Tone.Accent) : null, agents.Count == 0 ? Kit.Badge("Choose agents", Tone.Warning) : available < agents.Count ? Kit.Badge($"{available} of {agents.Count} ready", Tone.Warning) : Kit.Badge("Ready", Tone.Success)),
                team.Agents.Count == 0 ? Kit.Text("Uses your enabled agents", "caption") : Kit.Row(4, agents.Select(id => (Control?)Kit.Avatar(Workspace.Core.Registry.Get(id)?.Name ?? id, 22)).ToArray()),
                Kit.Text("Leader: " + (team.Leader == "auto" ? "automatic" : Workspace.Core.Registry.Get(team.Leader)?.Name ?? team.Leader), "caption")));
            var captured = team;
            var actions = Kit.Row(4,
                Kit.Button("Use", () => { Workspace.Settings.ActiveTeam = captured.Id; Workspace.SaveSettings(); RefreshTeams(); }, "subtle"),
                Kit.Button("Edit", () => _ = EditTeamAsync(captured), "subtle"),
                Kit.IconButton(Icons.Trash, $"Delete team {team.Name}", () => _ = DeleteTeamAsync(captured)));
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            _teams.Children.Add(Kit.Card(row, 12));
        }
        if (Workspace.Settings.Teams.Count == 0) _teams.Children.Add(Kit.Text("No saved groups yet.", "small"));
    }

    /// <summary>Whether the card offers "Check sign-in" (not signed in, no passive check) instead of "Test connection".</summary>
    internal static bool ShowsCheckSignIn(bool passiveAuthCheck, AuthState? state) => !passiveAuthCheck && state != AuthState.SignedIn;

    /// <summary>Splits the typed quality order into known agent ids (in order, once each) and unknown entries.</summary>
    internal static (List<string> Known, List<string> Unknown) SplitQualityOrder(string text, IEnumerable<string> agentIds)
    {
        var ids = agentIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = new List<string>();
        var unknown = new List<string>();
        foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var id = ids.FirstOrDefault(candidate => candidate.Equals(entry, StringComparison.OrdinalIgnoreCase));
            if (id is null) unknown.Add(entry);
            else if (!known.Contains(id)) known.Add(id);
        }
        return (known, unknown);
    }

    internal const string TeamNameRequiredText = "Give the team a name. Leave agents empty to inherit your enabled agents.";

    internal async Task EditTeamAsync(AgentTeam? team)
    {
        var name = new TextBox { Text = team?.Name ?? "", PlaceholderText = "Team name" };
        AutomationProperties.SetName(name, "Team name");
        var boxes = Workspace.Core.Registry.Adapters.Where(adapter => adapter is not ProviderAdapter).Select(adapter => new CheckBox { Content = adapter.Name, Tag = adapter.Id, IsChecked = team?.Agents.Contains(adapter.Id) ?? false }).ToList();
        var leaders = new List<(string, string)> { ("auto", "Automatic") };
        leaders.AddRange(Workspace.Core.Registry.Adapters.Where(adapter => adapter is not ProviderAdapter).Select(adapter => (adapter.Id, adapter.Name)));
        var leader = team?.Leader ?? "auto";
        var leaderBox = Kit.Combo(leaders, leader, value => leader = value);
        var missingName = Kit.Text(TeamNameRequiredText, "small", "WarningBrush");
        missingName.IsVisible = false;
        var body = Kit.Column(10, name, missingName, Kit.Text("Agents (none selected inherits your enabled agents)", "small"), Kit.Column(4, boxes.ToArray<Control?>()), Kit.SettingRow("Leader", null, leaderBox));
        // An empty name shows the dialog again with every choice kept, instead of closing and losing them.
        while (true)
        {
            if (body.Parent is ContentControl previous) previous.Content = null;
            if (await Window.Dialogs.ShowAsync(team is null ? "New team" : "Edit team", body, ["Save", "Cancel"]) != 0) return;
            if (!string.IsNullOrWhiteSpace(name.Text)) break;
            missingName.IsVisible = true;
        }
        var agents = boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
        team ??= new AgentTeam { Id = "team-" + Guid.NewGuid().ToString("N")[..8] };
        team.Name = name.Text.Trim();
        team.Agents = agents;
        team.Leader = leader;
        if (!Workspace.Settings.Teams.Contains(team)) Workspace.Settings.Teams.Add(team);
        Workspace.SaveSettings();
        RefreshTeams();
    }

    // ----------------------------------------------------------- providers

    private void RefreshProviders()
    {
        _providers.Children.Clear();
        var added = Workspace.Settings.Providers;
        var list = Kit.Column(10);
        foreach (var provider in added) list.Children.Add(ProviderRow(provider, isAdded: true));
        var available = ProviderPresets.All.Where(preset => added.All(item => item.Id != preset.Id)).ToList();
        if (available.Count > 0)
        {
            if (added.Count > 0) list.Children.Add(Kit.Divider());
            list.Children.Add(Kit.Text("Available to add", "caption"));
            foreach (var preset in available) list.Children.Add(ProviderRow(preset, isAdded: false));
        }
        _providers.Children.Add(Kit.Card(list));
    }

    private static Border CostBadge(ProviderProfile provider) => provider.Cost switch
    {
        CostLabel.Local => Kit.Badge("LOCAL", Tone.Success, Icons.Computer),
        CostLabel.Free => Kit.Badge("FREE", Tone.Success),
        CostLabel.FreeTier => Kit.Badge("FREE TIER", Tone.Info),
        CostLabel.Paid => Kit.Badge("PAID", Tone.Neutral),
        _ => Kit.Badge("Cost depends on connected providers", Tone.Neutral),
    };

    private Control ProviderRow(ProviderProfile provider, bool isAdded)
    {
        var hasKey = Workspace.Core.Platform.SecureStore.Get(ProviderService.SecretKey(provider.Id)) is { Length: > 0 };
        var usedBy = Workspace.Settings.AgentOptions.Where(pair => pair.Value.ProviderId == provider.Id).Select(pair => Workspace.Core.Registry.Get(pair.Key)?.Name ?? pair.Key).ToList();
        var badges = Kit.Wrap(CostBadge(provider),
            provider.Local ? Kit.Badge("Stays on this computer", Tone.Success, Icons.Computer) : Kit.Badge("Requests leave this computer", Tone.Neutral, Icons.Cloud),
            provider.NeedsKey ? Kit.Badge(hasKey ? "Key saved" : "Needs a key", hasKey ? Tone.Success : Tone.Warning, Icons.Lock) : null,
            usedBy.Count > 0 ? Kit.Badge("Used by " + string.Join(", ", usedBy), Tone.Accent) : null);
        var info = Kit.Column(4,
            Kit.Text(provider.Name, "body"),
            badges,
            Kit.Text(provider.Notes, "small"),
            Kit.Text(provider.BaseUrl + (provider.Homepage.Length > 0 ? "  ·  " + provider.Homepage : ""), "caption"));
        foreach (var text in info.Children.OfType<TextBlock>()) text.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var actions = isAdded
            ? Kit.Column(6,
                Kit.Button("List models", () => _ = ListProviderModelsAsync(provider), "", Icons.Search),
                provider.NeedsKey || !provider.Local ? Kit.Button(hasKey ? "Change the key" : "Add a key", () => _ = SetProviderKeyAsync(provider), provider.NeedsKey && !hasKey ? "primary" : "", Icons.Lock) : null,
                Kit.Button("Remove", () => _ = RemoveProviderAsync(provider), "subtle", Icons.Trash))
            : Kit.Column(6,
                Kit.Button("Add", () => { Workspace.Settings.Providers.Add(Clone(provider)); Workspace.SaveSettings(); Refresh(); Window.Toast($"{provider.Name} added", "Choose it on an agent that can use a custom service, then pick a model.", ToastKind.Success); }, "primary", Icons.Plus),
                provider.Homepage.Length > 0 ? Kit.Button("Learn more", () => OpenHttps(provider.Homepage), "subtle", Icons.External) : null);
        foreach (var button in actions.Children.OfType<Button>()) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(info);
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        return row;
    }

    private static ProviderProfile Clone(ProviderProfile preset) => new()
    {
        Id = preset.Id, Name = preset.Name, BaseUrl = preset.BaseUrl, NeedsKey = preset.NeedsKey, Local = preset.Local, Cost = preset.Cost, Notes = preset.Notes, Homepage = preset.Homepage,
    };

    private void OpenHttps(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) Workspace.Core.Platform.OpenUrl(uri);
    }

    private async Task ListProviderModelsAsync(ProviderProfile provider)
    {
        var result = await Workspace.Core.Providers.ListModelsAsync(provider, CancellationToken.None);
        if (result.Status != ModelDiscoveryStatus.Ok) { await Window.Dialogs.MessageAsync($"Models from {provider.Name}", result.Message); return; }
        var lines = result.Models.Take(40).Select(model => model.Id + (model.Facts.Length > 0 ? "  ·  " + model.Facts : "")).ToList();
        if (result.Models.Count > 40) lines.Add($"... and {result.Models.Count - 40} more");
        await Window.Dialogs.MessageAsync($"{result.Models.Count} models from {provider.Name}", string.Join("\n", lines));
    }

    /// <summary>
    /// Optional long-lived sign-in for Claude Code: 'claude setup-token' runs in a visible terminal and prints a token without saving it.
    /// The user pastes it here; T-Rex keeps it only in the secure store and passes it to Claude Code as CLAUDE_CODE_OAUTH_TOKEN.
    /// </summary>
    private async Task ClaudeTokenAsync(ClaudeCodeAdapter adapter)
    {
        var detection = Workspace.Core.Registry.DetectionForRun(adapter.Id);
        var saved = Workspace.Core.Platform.SecureStore.Get(ClaudeCodeAdapter.OAuthTokenKey) is { Length: > 0 };
        var box = new TextBox { PasswordChar = '•', PlaceholderText = "The token the command printed", MinWidth = 320 };
        AutomationProperties.SetName(box, "Claude Code long-lived token");
        var intro = Kit.Text($"Open the terminal, run 'claude setup-token' and finish the sign-in in your browser. It prints a token and does not save it anywhere. Paste the token here: T-Rex stores it in {Workspace.Core.Platform.SecureStore.Mechanism}, passes it only to Claude Code while it runs, and never shows or logs it."
            + (saved ? " A token is already saved; saving an empty field removes it." : ""), "body");
        intro.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var warning = ClaudeCodeAdapter.ApiKeyWarning(adapter.AgentEnvironment());
        var note = Kit.Text(warning, "caption");
        note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        note.IsVisible = warning.Length > 0;
        var choice = await Window.Dialogs.ShowAsync("Claude Code long-lived token", Kit.Column(8, intro, note, box), ["Open terminal", "Save", "Cancel"]);
        if (choice == 0)
        {
            if (detection.Path is null || !Workspace.Core.Platform.RunInTerminal(detection.Path, ["setup-token"], Workspace.Project?.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                Window.Toast("Could not open a terminal", "Open a terminal yourself and run: claude setup-token", ToastKind.Error);
            return;
        }
        if (choice != 1) return;
        if (string.IsNullOrWhiteSpace(box.Text) && !saved) return;
        adapter.SaveOAuthToken(box.Text);
        Workspace.Core.Registry.ResetHealth(adapter.Id);
        Window.Toast(string.IsNullOrWhiteSpace(box.Text) ? "Token removed" : "Token saved", "Claude Code uses it from its next run.", ToastKind.Success);
        Refresh();
    }

    private async Task SetProviderKeyAsync(ProviderProfile provider)
    {
        var box = new TextBox { PasswordChar = '•', PlaceholderText = "API key", MinWidth = 320 };
        AutomationProperties.SetName(box, $"{provider.Name} API key");
        var intro = Kit.Text($"Paste the API key you created in your {provider.Name} account. It is stored in {Workspace.Core.Platform.SecureStore.Mechanism}, passed to the selected agent only while it runs, and never shown or logged.", "body");
        intro.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        if (await Window.Dialogs.ShowAsync($"{provider.Name} API key", Kit.Column(8, intro, box), ["Save", "Cancel"]) != 0 || string.IsNullOrWhiteSpace(box.Text)) return;
        Workspace.Core.Platform.SecureStore.Set(ProviderService.SecretKey(provider.Id), box.Text.Trim());
        Window.Toast("API key saved", $"{provider.Name} can now be used.", ToastKind.Success);
        Refresh();
    }

    private async Task RemoveProviderAsync(ProviderProfile provider)
    {
        if (!await Window.ConfirmAsync($"Remove {provider.Name}?", "Agents using it go back to their own default service. A saved API key is deleted.", "Remove", "Cancel")) return;
        Workspace.Settings.Providers.RemoveAll(item => item.Id == provider.Id);
        foreach (var options in Workspace.Settings.AgentOptions.Values.Where(options => options.ProviderId == provider.Id)) { options.ProviderId = ""; options.Model = ""; options.CustomModel = false; }
        Workspace.Core.Platform.SecureStore.Delete(ProviderService.SecretKey(provider.Id));
        Workspace.SaveSettings();
        Refresh();
    }

    private async Task AddCustomProviderAsync()
    {
        var name = new TextBox { PlaceholderText = "Name, for example My LM server", MinWidth = 320 };
        var url = new TextBox { PlaceholderText = "https://example.com/v1 or http://127.0.0.1:8080/v1", MinWidth = 320 };
        var local = new CheckBox { Content = "It runs on this computer" };
        var key = new CheckBox { Content = "It needs an API key" };
        AutomationProperties.SetName(name, "Provider name");
        AutomationProperties.SetName(url, "Base URL");
        var intro = Kit.Text("Any OpenAI-compatible endpoint that supports the Responses API. Use https for services on the internet; plain http is allowed only for this computer.", "small");
        intro.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        if (await Window.Dialogs.ShowAsync("Add a custom endpoint", Kit.Column(8, intro, name, url, local, key), ["Add", "Cancel"]) != 0) return;
        var baseUrl = (url.Text ?? "").Trim().TrimEnd('/');
        var displayName = (name.Text ?? "").Trim();
        if (displayName.Length == 0 || !ProviderService.IsValidBaseUrl(baseUrl, local.IsChecked == true))
        {
            await Window.Dialogs.MessageAsync("Not added", "Enter a name and a valid address (https, or http only for this computer).");
            return;
        }
        var id = "custom-" + new string(displayName.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        if (Workspace.Settings.Providers.Any(item => item.Id == id)) id += "-" + Guid.NewGuid().ToString("N")[..4];
        Workspace.Settings.Providers.Add(new ProviderProfile { Id = id, Name = displayName, BaseUrl = baseUrl, Local = local.IsChecked == true, NeedsKey = key.IsChecked == true, Cost = local.IsChecked == true ? CostLabel.Local : CostLabel.Unknown, Notes = "Added by you." });
        Workspace.SaveSettings();
        Refresh();
    }

    // -------------------------------------------------------- other tools

    private static readonly Dictionary<string, (string LearnMore, string Why)> NotYetIntegrated = new()
    {
        ["copilot-cli"] = ("https://github.com/github/copilot-cli", "Evaluated: its non-interactive mode prints plain text only, so T-Rex cannot tell tool steps and results apart reliably yet."),
        ["aider"] = ("https://aider.chat", "Evaluated: runs with --message, but reports plain text and edits through its own git commits; no structured result for T-Rex to verify yet."),
        ["cursor-agent"] = ("https://cursor.com/cli", "Not evaluated in depth yet."),
        ["qwen-code"] = ("https://github.com/QwenLM/qwen-code", "Not evaluated in depth yet."),
    };

    private void OpenInEditor(DiscoveredItem item)
    {
        if (Workspace.Project is not { } project) { Window.Toast("Open a project first", "Choose a project folder, then open it in the editor.", ToastKind.Info); return; }
        if (!Editors.Open(Workspace.Core.Platform, item.Id, item.Location, project.Path, Workspace.Core.Log))
            Window.Toast($"Could not open {item.Name}", "Start the editor yourself and open the project folder from there.", ToastKind.Error);
    }

    private void RefreshDetected()
    {
        _detected.Children.Clear();
        var items = Workspace.Scan?.Items.Where(item => !item.HasAdapter && item.Status is not AgentStatus.NotInstalled).OrderBy(item => item.Kind).ThenBy(item => item.Name).ToList() ?? [];
        if (items.Count == 0) { _detected.Children.Add(Kit.Text(Workspace.Scanning ? "Scanning..." : "No other AI found on this computer.", "small")); return; }
        var list = Kit.Column(8);
        foreach (var item in items)
        {
            var kind = item.Kind switch { DiscoveredKind.Ide => "Editor", DiscoveredKind.Tool => "Tool", DiscoveredKind.Integration => "Integration", _ => "Agent" };
            var captured = item;
            var editor = item.Kind == DiscoveredKind.Ide && Editors.IsEditor(item.Id) && item.Status == AgentStatus.DetectedUnsupported;
            var launchable = editor && Editors.Launchable(Workspace.Core.Platform.Os, item.Location) is not null;
            var preferred = Workspace.Settings.PreferredEditor == item.Id;
            var notYet = item.Kind == DiscoveredKind.Agent && NotYetIntegrated.ContainsKey(item.Id);
            var (text, tone, detail) = editor ? (preferred ? "Preferred editor" : "Editor", preferred ? Tone.Accent : Tone.Info, "T-Rex opens your project in it. T-Rex does not control the editor.")
                : notYet ? ("Not available yet", Tone.Neutral, NotYetIntegrated[item.Id].Why)
                : item.Status == AgentStatus.Available ? (Look(item.Status).Item1, Tone.Success, item.Detail)
                : (Look(item.Status).Item1, Look(item.Status).Item2, item.Detail);
            var actions = Kit.Row(6);
            if (editor)
            {
                if (launchable) actions.Children.Add(Kit.Button($"Open in {item.Name}", () => OpenInEditor(captured), "primary", Icons.External, $"Open the current project in {item.Name}"));
                actions.Children.Add(preferred
                    ? Kit.Button("Stop using as preferred", () => { Workspace.Settings.PreferredEditor = ""; Workspace.SaveSettings(); Refresh(); }, "subtle")
                    : Kit.Button("Use as preferred editor", () => { Workspace.Settings.PreferredEditor = captured.Id; Workspace.SaveSettings(); Refresh(); Window.Toast($"{captured.Name} is your editor", "Files in the workspace panel now have 'Open in editor'.", ToastKind.Success); }, "", Icons.Check));
            }
            else if (notYet)
            {
                var learnMore = NotYetIntegrated[item.Id].LearnMore;
                actions.Children.Add(Kit.Button("Learn more", () => OpenHttps(learnMore), "subtle", Icons.External));
                actions.Children.Add(Kit.Button("Request support for this tool", () => OpenHttps($"https://github.com/{Trex.Core.TrexInfo.Repository}/issues/new?title=" + Uri.EscapeDataString($"Integration request: {captured.Name}")), "subtle", Icons.External, "Opens a new GitHub issue in your browser; nothing is sent until you submit it there"));
            }
            var detailText = Kit.Text(detail, "caption");
            detailText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            var infoColumn = Kit.Column(2, Kit.Row(8, Kit.Text(item.Name, "body"), Kit.Text(kind + (item.Version.Length > 0 ? " · " + item.Version : ""), "caption"), Kit.Badge(text, tone)), detailText);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(infoColumn);
            Grid.SetColumn(actions, 1);
            actions.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(actions);
            list.Children.Add(row);
        }
        _detected.Children.Add(Kit.Card(list));
    }
}
