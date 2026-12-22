using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Updates;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>Settings, grouped in plain-language sections. Diagnostics live here too.</summary>
public sealed partial class SettingsPage(MainWindow window) : AppPage(window)
{
    /// <summary>
    /// Where these choices also live. The tester went looking for an "Approvals button" on Home and there is none: the
    /// approvals live in Home's + menu, so the sentence names the menu and not a button that does not exist.
    /// </summary>
    internal const string PermissionsNote = "How often T-Rex asks, and what agents may do. Also in Home, in the + menu, under Approvals.";

    private readonly StackPanel _sections = new() { Spacing = 2 };
    private readonly ContentControl _body = new();
    /// <summary>The open section's name and its one-line explanation. It stays put while the section scrolls.</summary>
    private readonly ContentControl _title = new();
    private string _section = "general";

    /// <summary>The section on screen, so a test can check that a link landed where it promised.</summary>
    internal string CurrentSection => _section;
    private UpdateInfo? _update;

    public override string Id => "settings";
    public override string Title => "Settings";
    public override string Icon => Icons.Gear;

    // Sections are settings only. A row that just leaves Settings for a page already in the sidebar is not a setting.
    internal static readonly (string Id, string Title)[] Sections =
    [
        ("general", "General"), ("appearance", "Appearance"), ("notifications", "Notifications & Sounds"),
        ("providers", "Agents & Providers"), ("models", "Models & Reasoning"), ("safety", "Permissions"), ("recovery", "Time limits"),
        ("updates", "Updates"), ("privacy", "Privacy & Security"), ("backup", "Backup and import"), ("sessions", "Activity"),
        ("advanced", "Performance"), ("diagnostics", "Diagnostics"),
    ];

    /// <summary>The headings in the section list, each with the first section under it.</summary>
    private static readonly (string First, string Title)[] Groups = [("general", "You"), ("providers", "Your AI"), ("updates", "This app")];

    private static string SectionIcon(string id) => id switch
    {
        "appearance" => Icons.Sun, "notifications" => Icons.Alert, "providers" => Icons.Agent, "models" => Icons.Brain, "safety" => Icons.Shield,
        "recovery" => Icons.History, "updates" => Icons.Download, "privacy" => Icons.Lock, "backup" => Icons.Copy, "sessions" => Icons.Pulse,
        "advanced" => Icons.Computer, "diagnostics" => Icons.Info, _ => Icons.Gear,
    };

    /// <summary>What a person may look for that isn't in a section's title, so the search finds "dark" under Appearance.</summary>
    private static string SectionWords(string id) => id switch
    {
        "general" => "start sign in startup minimized open files setup about version", "appearance" => "theme dark light background text size font color",
        "notifications" => "sound alert finished", "providers" => "sign in account codex claude opencode antigravity", "models" => "model reasoning effort",
        "safety" => "permission approvals access undo ask full extended", "recovery" => "timeout limit stall switch agent retry", "updates" => "update version download install",
        "privacy" => "cloud data keys password secure", "backup" => "restore point export import", "sessions" => "history delete chats keep days",
        "advanced" => "safe mode data folder logs", _ => "report repair scan help",
    };

    protected override Control Build()
    {
        _body.MaxWidth = 760;
        // The section list lives in the window's left sidebar while Settings is open (see SidebarView): the page is only the content.
        var grid = new Grid();
        _body.VerticalAlignment = VerticalAlignment.Top;
        var bodyScroll = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        grid.Children.Add(bodyScroll);
        var page = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        _title.MaxWidth = 760; _title.Margin = new Thickness(0, 0, 0, Kit.Space4);
        page.Children.Add(_title);
        Grid.SetRow(grid, 1);
        page.Children.Add(grid);
        var view = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(Kit.Space6, Kit.Space5, Kit.Space6, Kit.Space6), MaxWidth = 808, HorizontalAlignment = HorizontalAlignment.Stretch, Child = page },
        };
        Show();
        return view;
    }

    private Control? _sidebarView;

    /// <summary>
    /// What the window's left sidebar shows while Settings is open: a way back and the list of sections. The sidebar's usual buttons give
    /// way to it, so a person never scrolls inside the page to find where to go next.
    /// </summary>
    internal Control SidebarView(Action back)
    {
        if (_sidebarView is not null) return _sidebarView;
        BuildNav();
        var arrow = Kit.Icon(Icons.Chevron, 14);
        arrow.RenderTransform = new Avalonia.Media.RotateTransform(180);
        var backButton = new Button { Content = Kit.Row(10, arrow, new TextBlock { Text = "Back to T-Rex", VerticalAlignment = VerticalAlignment.Center }) };
        backButton.Classes.Add("nav");
        backButton.Click += (_, _) => back();
        AutomationProperties.SetName(backButton, "Back to T-Rex");
        DockPanel.SetDock(backButton, Dock.Top);
        var title = new TextBox { PlaceholderText = "Find a setting", MinHeight = 30, Padding = new Thickness(9, 4), Margin = new Thickness(0, 8, 0, 4) };
        AutomationProperties.SetName(title, "Find a setting");
        title.TextChanged += (_, _) => Filter(title.Text ?? "");
        title.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && _nav.FirstOrDefault(pair => pair.Value.IsVisible).Key is { } first) { e.Handled = true; _section = first; Show(); }
        };
        DockPanel.SetDock(title, Dock.Top);
        _sidebarView = new DockPanel
        {
            Children = { backButton, title, new ScrollViewer { Content = _sections, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } },
        };
        return _sidebarView;
    }

    public void ShowSection(string id)
    {
        _section = Sections.Any(section => section.Id == id) ? id : "general";
        Show();
    }

    public override void OnShown() => Show();

    /// <summary>The section list is built once and only its active mark changes. Rebuilding it on every click destroyed the
    /// button the pointer was still pressing, and the mouse-up landed on whichever button had taken its place, so a click opened a
    /// section nobody clicked (trial: four times in a row, and one section could not be reached at all).</summary>
    private readonly Dictionary<string, Button> _nav = new(StringComparer.Ordinal);

    private void BuildNav()
    {
        if (_nav.Count > 0) return;
        foreach (var (id, title) in Sections)
        {
            if (Groups.FirstOrDefault(group => group.First == id) is { Title: { } heading })
            {
                var caption = Kit.Text(heading, "caption", "Text3Brush");
                caption.Margin = new Thickness(9, _groupTitles.Count == 0 ? 4 : 12, 0, 2);
                _groupTitles.Add(caption);
                _sections.Children.Add(caption);
            }
            var button = new Button { Content = Kit.Row(12, Kit.Icon(SectionIcon(id), 16), new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Classes.Add("nav");
            button.Click += (_, _) => { _section = id; Show(); };
            AutomationProperties.SetName(button, title);
            _nav[id] = button;
            _sections.Children.Add(button);
        }
    }

    private readonly List<Control> _groupTitles = [];

    /// <summary>Leaves only the sections that match what the person typed; the headings step aside while they search.</summary>
    internal void Filter(string text)
    {
        BuildNav();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (id, title) in Sections)
            _nav[id].IsVisible = words.All(word => title.Contains(word, StringComparison.CurrentCultureIgnoreCase) || SectionWords(id).Contains(word, StringComparison.CurrentCultureIgnoreCase));
        foreach (var heading in _groupTitles) heading.IsVisible = words.Length == 0;
    }

    private void Show()
    {
        BuildNav();
        foreach (var (id, button) in _nav)
        {
            var active = id == _section;
            if (button.Classes.Contains("active") != active) { if (active) button.Classes.Add("active"); else button.Classes.Remove("active"); }
        }
        Control section = _section switch
        {
            "appearance" => Appearance(),
            "providers" => ProviderReadiness(),
            "models" => ModelsSection(),
            "tools" => SettingsLink("Tools", "Manage installed tools, connections and their permissions.", "Open tools", "connections"),
            "safety" => Safety(),
            "privacy" => Privacy(),
            "sessions" => SessionsSection(),
            "recovery" => RecoverySection(),
            "notifications" => Notifications(),
            "updates" => Updates(),
            "backup" => Backup(),
            "advanced" => Advanced(),
            "diagnostics" => Diagnostics(),
            _ => General(),
        };
        // The section's own heading is the page's title: "Settings" above "General" said the same thing twice.
        if (section is not StackPanel column) { _title.Content = Kit.PageHeader(Sections.First(item => item.Id == _section).Title); _body.Content = Kit.Card(section, 20); return; }
        if (column.Children.FirstOrDefault() is { } heading && heading.Classes.Contains("section-header"))
        {
            column.Children.Remove(heading);
            heading.Margin = new Thickness(2, 0, 0, 0);
            if (Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(heading).OfType<TextBlock>().FirstOrDefault() is { } name) { name.Classes.Remove("subtitle"); name.Classes.Add("title"); }
            _title.Content = heading;
        }
        _body.Content = Kit.Grouped(column.Children);
    }

    private Control ModelsSection()
    {
        var choose = Kit.Button("Choose models", () => _ = ModelPicker.ShowAsync(Window, Workspace,
            Workspace.Members().Select(member => member.Adapter).DistinctBy(adapter => adapter.Id).ToArray(), Workspace.Project), "primary");
        var header = Kit.SectionHeader("Models & Reasoning", "Choose a model and its supported reasoning effort.");
        // Say which state this is: no model is known yet, and the button is how the list is asked for.
        return Kit.Column(10, header, Kit.SettingRow("Models", AnyModelsKnown()
            ? "Pick the model each agent uses and how much it thinks before it answers."
            : "No models yet. Choose an AI service on an agent's card and T-Rex asks it which models it offers; the answer appears here.", choose));
    }

    /// <summary>True when any member's provider has already answered with at least one model.</summary>
    private bool AnyModelsKnown() => Workspace.Members().Any(member =>
        Workspace.Core.Models.Cached(member.Id, "", Workspace.Project?.Path) is { Models.Count: > 0 });

    private TrexSettings S => Workspace.Settings;
    private void Save() => Workspace.SaveSettings();

    private Control ProviderReadiness()
    {
        var panel = Kit.Column(10, Kit.SectionHeader("Agents & Providers", "Check that your AI accounts work for this project.",
            Kit.Button("Open agents", () => Window.Navigate("agents"), "", Icons.Agent)));
        foreach (var member in Workspace.Members().DistinctBy(member => member.Id))
        {
            var state = Workspace.Readiness(member.Id);
            var evidence = Workspace.ExecutionEvidence(member);
            // The route check can open a connection to a custom endpoint, so the page shows the last known answer and updates when it arrives.
            var routeText = Kit.Text("", "small", "WarningBrush");
            var routePath = Workspace.Project?.Path;
            void ShowRoute()
            {
                var known = Workspace.ModelRouteProblemCached(member, routePath, ShowRoute);
                routeText.Text = known;
                routeText.IsVisible = known.Length > 0;
            }
            ShowRoute();
            var route = routeText.Text ?? "";
            var auth = state == AgentReadiness.InstalledAuthRequired ? "Sign-in required"
                : AgentReadinessText.Auth(Workspace.Auth.GetValueOrDefault(member.Id));
            var installation = state is AgentReadiness.InstalledReady or AgentReadiness.InstalledAuthRequired or AgentReadiness.InstalledUnverified
                ? "Installed" : AgentReadinessText.Label(state);
            var project = Workspace.Project?.Path;
            var selectedModel = member.Model ?? "Auto model";
            if (route.Length == 0 && member.Model is { } model
                && Workspace.Core.Models.Cached(member.Id, "", project) is { Status: ModelDiscoveryStatus.Ok } catalog
                && !Workspace.Core.Models.IsStale(member.Id, "", project) && catalog.Models.Any(item => item.Id == model))
                selectedModel += " · in live catalog";
            var facts = Kit.Column(2, Kit.Text(installation + " · " + auth, "small"), Kit.Text(selectedModel, "small"),
                Kit.Text((evidence.Read ? "Read verified" : "Reading files: not tested yet") + " · "
                    + (evidence.Write ? "Workspace write verified" : "Changing files: not tested yet"), "caption"), routeText);
            var buttons = Kit.Row(4);
            if (member.Adapter is AntigravityAdapter && AntigravityAdapter.CommandAutoUnsupportedOnWindows)
                facts.Children.Add(Kit.Text(AntigravityAdapter.WindowsCompatibilityNote, "small", "WarningBrush"));
            if (member.Adapter is AntigravityAdapter && Workspace.Project is { } workspace)
            {
                var binding = WorkspaceMcpTransport.CheckAntigravityBinding(workspace.Path);
                var grant = S.Permissions.ReadFiles && S.Permissions.McpTools ? "File reads and connected tools enabled" : "File reads or connected tools disabled";
                var writes = S.Permissions.WriteProject && workspace.AllowWrites != false ? "Project writes enabled" : "Project writes unavailable";
                facts.Children.Add(Kit.Text($"T-Rex · {grant} · {writes}", "caption"));
                facts.Children.Add(Kit.Text(binding switch
                {
                    AntigravityWorkspaceBinding.Ready => "Workspace tools · Connection set up. Authorization is checked during use.",
                    AntigravityWorkspaceBinding.StaleRelay => "Workspace tools · Connection points to a previous T-Rex version.",
                    AntigravityWorkspaceBinding.Missing => "Workspace tools · This project is not set up yet.",
                    _ => "Workspace tools · Review the conflicting entries in the project's .agents folder.",
                }, "caption"));
                if (installation == "Installed" && !Workspace.IsRunning)
                    buttons.Children.Add(Kit.Button(binding switch
                    {
                        AntigravityWorkspaceBinding.Ready => "Recheck workspace tools",
                        AntigravityWorkspaceBinding.StaleRelay => "Repair workspace tools",
                        AntigravityWorkspaceBinding.Conflicting => "Recheck workspace setup",
                        _ => "Set up workspace tools",
                    }, () => _ = ConfigureWorkspaceMcpAsync(workspace, member.Id), "subtle"));
            }
            if (state == AgentReadiness.InstalledAuthRequired && member.Adapter.Setup.CanSignIn)
                buttons.Children.Add(Kit.Button("Sign in", () => _ = Workspace.StartSignInAsync(member.Id), "subtle"));
            if (member.Adapter is OpenCodeAdapter)
            {
                buttons.Children.Add(Kit.Button("Choose model", () => _ = ModelPicker.ShowAsync(Window, Workspace, [member.Adapter], Workspace.Project), "subtle"));
                if (state is AgentReadiness.InstalledReady or AgentReadiness.InstalledUnverified)
                    buttons.Children.Add(Kit.Button("Connect provider", () => _ = Workspace.StartSignInAsync(member.Id), "subtle"));
                if (Workspace.Project is not null && member.Model is { Length: > 0 } && !Workspace.IsRunning)
                    buttons.Children.Add(Kit.Button("Verify read access", () => _ = Workspace.StartAsync(
                        "Inspect the selected project using native read tools. List its immediate files. Read one text file if available and report its name. Do not change anything or run shell commands.",
                        agentIds: [member.Id], mode: ChatMode.Ask), "subtle"));
            }
            panel.Children.Add(Kit.DetailRow(member.Name, facts, buttons));
        }
        return panel;
    }

    private async Task ConfigureWorkspaceMcpAsync(ProjectProfile workspace, string agentId)
    {
        if (Workspace.IsRunning || !ReferenceEquals(Workspace.Project, workspace)
            || !await Workspace.EnsureAntigravityWorkspaceBindingAsync(workspace)) return;
        if (ReferenceEquals(Workspace.Project, workspace))
            await Workspace.StartAsync("Use T-Rex workspace MCP. Call list_entries for . and report the result. Use read-only access.",
                agentIds: [agentId], mode: ChatMode.Ask);
    }

    private Control SettingsLink(string title, string detail, string label, string page) =>
        Kit.Column(10, Kit.SectionHeader(title, detail), Kit.Button(label, () => Window.Navigate(page), "primary"));

    private static ToggleSwitch Toggle(bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsChecked = value, OnContent = "", OffContent = "" };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        return toggle;
    }

    private Control General()
    {
        var executable = Environment.ProcessPath ?? "";
        return Kit.Column(4,
            Kit.SectionHeader("General"),
            Kit.SettingRow("Start T-Rex when you sign in", OperatingSystem.IsMacOS() ? "Adds a login item for your user only." : "Starts for your user only; no administrator rights.", Toggle(S.StartWithSystem, value =>
            {
                try { Workspace.Core.Platform.SetStartWithSystem(value, executable); }
                catch (Exception ex)
                {
                    Window.Toast("Could not change start-up setting", ex.Message, ToastKind.Error);
                    Show();
                    return;
                }
                S.StartWithSystem = value;
                Save();
            })),
            // The scope belongs in the label, not in a caption doing the control's work: the switch governs opening T-Rex, and a sign-in
            // launch minimises on its own flag whatever this is set to (App.axaml.cs:110). A caption under a switch that says what the switch
            // does not do leaves the person believing the switch promised more.
            Kit.SettingRow("Start minimized when I open T-Rex", "Sign-in launches always start minimized.", Toggle(S.LaunchMinimized, value => { S.LaunchMinimized = value; Save(); })),
            Kit.SettingRow("Open finished files automatically", "Opens the result in the workspace or offers a switch when a utility is in use.",
                Toggle(S.AutoPreviewCompletedArtifacts, value => { S.AutoPreviewCompletedArtifacts = value; Save(); })),
            Kit.SettingRow("Setup", "Scan this computer, then choose agents, skills and a project.", Kit.Button("Open setup", () => Window.ShowOnboarding())),
            Kit.SectionHeader("About T-Rex"),
            Kit.SettingRow($"Version {TrexInfo.VersionLine}", "Free and open source.",
                Kit.Row(8, Kit.Button("Updates", () => ShowSection("updates"), "subtle"),
                    Kit.Button("GitHub", () => Workspace.Core.Platform.OpenUrl(new Uri("https://github.com/Abdullah-Dawoud/T-Rex")), "subtle", Icons.External))));
    }

    private Control Appearance()
    {
        var scale = new Slider { Minimum = 0.85, Maximum = 1.6, Value = S.TextScale, Width = 220, TickFrequency = 0.05, IsSnapToTickEnabled = true };
        AutomationProperties.SetName(scale, "Text size");
        var label = Kit.Text($"{S.TextScale:P0}", "small");
        scale.ValueChanged += (_, _) => { S.TextScale = Math.Round(scale.Value, 2); label.Text = $"{S.TextScale:P0}"; App.ApplyTextScale(S.TextScale); Save(); };
        return Kit.Column(4,
            Kit.SectionHeader("Appearance"),
            Kit.SettingRow("Background in dark mode", "The surface colours T-Rex uses when the theme is dark.",
                Kit.Combo([(BackgroundStyle.Black, "Black (default)"), (BackgroundStyle.BlueTinted, "Blue-tinted dark")],
                    S.BackgroundStyle, value => { S.BackgroundStyle = value; Save(); App.ApplyBackground(value); })),
            Kit.SettingRow("Theme", "System follows your computer, including high-contrast mode. Changes apply immediately.",
                Kit.Combo([(ThemeChoice.System, "System"), (ThemeChoice.Light, "Light"), (ThemeChoice.Dark, "Dark")], S.Theme, value => { S.Theme = value; Save(); App.ApplyTheme(value); })),
            Kit.SettingRow("Text size", "Makes all text larger or smaller.", Kit.Row(8, scale, label)));
    }

    /// <summary>The permission choices, each group in a card of its own under its heading, like every other section.</summary>
    private Control Safety()
    {
        var page = Kit.Column(4, Kit.SectionHeader("Permissions", PermissionsNote));
        foreach (var item in Rows(PermissionsView.Build(Workspace)).Concat(Rows(AgentAccess())).ToArray())
        {
            (item.Parent as Panel)?.Children.Remove(item);
            page.Children.Add(item is TextBlock text && text.Classes.Contains("subtitle") ? Kit.SectionHeader(text.Text ?? "") : item);
        }
        page.Children.Add(Kit.SectionHeader("Undo"));
        page.Children.AddRange([
        Kit.SettingRow("Ask before changes that cannot be undone", "In Smart approvals, T-Rex asks once per request when there is no undo point to go back to, unless you trusted the folder.", Toggle(S.Approvals.AskBeforeWrites, value => { S.Approvals.AskBeforeWrites = value; Save(); })),
        Kit.SettingRow("Keep an undo point before the AI changes files", "Lets you undo a task's changes. Needs Git in this project.", Toggle(S.Approvals.SnapshotBeforeWrites, value => { S.Approvals.SnapshotBeforeWrites = value; Save(); }))]);
        return page;

        static IEnumerable<Control> Rows(Control block) => block is StackPanel panel
            ? panel.Children.SelectMany(child => child.Classes.Contains("rows") ? Rows(child) : [child]) : [block];
    }

    private Control Privacy() => Kit.Column(10,
        Kit.SectionHeader("Privacy & Security"),
        Kit.Text("T-Rex itself sends nothing about you anywhere and needs no account. Your settings, chats and logs stay on this computer.", "body"),
        Kit.Text("What you connect to it is different: cloud agents (Codex, Antigravity, Claude Code, Gemini CLI, OpenCode with a cloud provider, Ollama cloud models) send your requests and the files they read to their providers under the providers' terms. Ollama with local models keeps everything on this computer. Each agent's destination is shown on the AI Team page.", "small"),
        Kit.Text("T-Rex connects to sources for tools, models and skills you choose to check or download. Release update checks depend on the build and your settings.", "small"),
        Kit.SettingRow("Explain cloud use before the first request in a project", "On, T-Rex explains which cloud services receive this project's data before the first request. Off, it goes ahead without that explanation. No agent is switched off and nothing is sent differently.", Toggle(S.Privacy.ExplainCloudUse, value => { S.Privacy.ExplainCloudUse = value; Save(); })),
        Kit.SettingRow("Where passwords and keys are kept", Workspace.Core.Platform.SecureStore.IsOsProtected ? "Protected by the operating system." : "No secure key store was found on this computer, so keys are saved in a private file that is not encrypted. Anyone who can use this computer can read them.", Kit.Text(Workspace.Core.Platform.SecureStore.Mechanism, "small")));

    private Control SessionsSection()
    {
        // Retention removes history, so the row states what the setting will actually remove and what cap is in force. The cap is applied
        // at start-up even when the period reads "Forever", and the count makes that visible before anything is deleted.
        var outcome = Kit.Text("", "small");
        void Describe(int days)
        {
            var expired = Workspace.Core.Sessions.CountExpired(days, S.Sessions.MaxSessions);
            outcome.Text = expired == 0
                ? "No saved chat is removed by this setting."
                : $"{expired} saved chat{(expired == 1 ? "" : "s")} will be removed the next time T-Rex starts. Running chats are kept.";
            outcome.IsVisible = true;
        }
        var failed = Workspace.Core.Sessions.LastRetentionFailures;
        var failure = failed == 0 ? null
            : Kit.Text($"{failed} expired chat{(failed == 1 ? "" : "s")} could not be deleted (locked, read-only or access denied). {(failed == 1 ? "It stays" : "They stay")} in history and the next start tries again.", "small", "WarningBrush");
        var section = Kit.Column(4,
            Kit.SectionHeader("Activity"),
            Kit.SettingRow("Keep activity", $"Older activity is deleted automatically. A request that is still running is never deleted. At most {S.Sessions.MaxSessions} entries are kept, even when the period is Forever.",
                Kit.Combo([(30, "30 days"), (90, "90 days"), (365, "1 year"), (0, "Forever")], S.Sessions.RetentionDays, value => { S.Sessions.RetentionDays = value; Save(); Describe(value); })),
            outcome,
            failure,
            Kit.SettingRow("Delete all activity", "Removes T-Rex history only. Project files are not touched.", Kit.Button("Delete all...", async () =>
            {
                if (!await Window.ConfirmAsync("Delete all activity?", "This cannot be undone. Requests that are still running are kept. Project files are not touched.", "Delete all", "Cancel")) return;
                // Running sessions are never deleted, as the retention setting above promises.
                var running = Workspace.RunningSessionIds.ToHashSet(StringComparer.Ordinal);
                if (Workspace.IsRunning && Workspace.Session is { } current) running.Add(current.Id);
                var (deleted, skipped) = Workspace.Core.Sessions.DeleteAllExceptRunning(running);
                Window.Toast("Chats deleted", skipped == 0 ? "History is empty."
                    : $"Deleted {deleted}. Kept {skipped} running chat{(skipped == 1 ? "" : "s")}; delete {(skipped == 1 ? "it" : "them")} after {(skipped == 1 ? "it stops" : "they stop")}.", ToastKind.Success);
            }, "danger", Icons.Trash)));
        Describe(S.Sessions.RetentionDays);
        return section;
    }

    private Control Updates()
    {
        if (!Workspace.Core.Updates.ReleaseUpdatesEnabled)
            return Kit.Column(8, Kit.SectionHeader("Updates"),
                Kit.Text($"This build uses T-Rex {TrexInfo.VersionLine}. Release updates are disabled. Use a verified T-Rex package to upgrade.", "body"));

        var status = Kit.Text(_update?.Message ?? $"You have T-Rex {TrexInfo.VersionLine}.", "small");
        var progress = new ProgressBar { IsVisible = false, Minimum = 0, Maximum = 1, Height = 6 };
        // One step: download, verify (signature over SHA256SUMS.txt, then the package and the release's installer), close, install, start the new version.
        var install = Kit.Button("Restart to update", async () =>
        {
            if (_update is null) return;
            if (Workspace.IsRunning && !await Window.ConfirmAsync("Restart to update?", "A request is still running. Restarting stops it; its history is kept.", "Restart to update", "Cancel")) return;
            try
            {
                progress.IsVisible = true;
                status.Text = $"Downloading T-Rex {_update.LatestVersion}...";
                var downloaded = await Workspace.Core.Updates.DownloadAsync(_update, new Progress<double>(value => progress.Value = value), CancellationToken.None);
                status.Text = $"Signature and checksum verified. T-Rex restarts as {downloaded.Version}.";
                Workspace.Core.Updates.StartInstaller(downloaded);
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                status.Text = _update.Message;
                await Window.Dialogs.MessageAsync("Update not installed", "T-Rex kept the version you have.\n\n" + ex.Message + "\n\nYou can download T-Rex by hand: " + (_update.ManualDownloadUrl.Length > 0 ? _update.ManualDownloadUrl : Trex.Core.Updates.ReleaseRuntimes.ManualDownloadPage("")));
            }
            finally { progress.IsVisible = false; }
        }, "primary", Icons.Download);
        install.IsVisible = _update?.Available == true;
        // When this computer cannot take the new version through the updater, offer the release page and no install button.
        var manual = Kit.Button("Open download page", () =>
        {
            if (Uri.TryCreate(_update?.ManualDownloadUrl, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps) Workspace.Core.Platform.OpenUrl(page);
        }, "", Icons.Download);
        manual.IsVisible = UpdateOffersManualDownload(_update);
        return Kit.Column(10,
            Kit.SectionHeader("Updates", "Updates come from T-Rex's GitHub releases and are checked before anything runs."),
            Kit.DetailRow("Your version", status, Kit.Row(8, Kit.Button("Check now", async () => { status.Text = "Checking..."; _update = await Workspace.Core.Updates.CheckAsync(CancellationToken.None); Show(); }, "", Icons.Refresh), install, manual)),
            _update?.Available == true && _update.Notes.Length > 0 ? new Expander { Header = "What's new", Content = Kit.Selectable(_update.Notes, "small"), HorizontalAlignment = HorizontalAlignment.Stretch } : null,
            progress,
            Kit.SettingRow("Check for updates automatically", "Once a day, when T-Rex starts.", Toggle(S.CheckForUpdates, value => { S.CheckForUpdates = value; Save(); })),
            Kit.Text(SignatureCaption(_update), "caption"));
    }

    /// <summary>What the last check found about the release signature, from the real check rather than the asset list.</summary>
    public static string SignatureCaption(UpdateInfo? update) => update?.SignatureState switch
    {
        ReleaseSignatureState.Verified => "Signature verified: SHA256SUMS.txt is signed with the T-Rex release key. The package and the installer are checked against it before anything runs.",
        ReleaseSignatureState.Invalid => "The signature does not match the T-Rex release key. T-Rex installs only releases signed with its key.",
        ReleaseSignatureState.Missing => "This release has no signature. T-Rex installs only releases signed with its key.",
        _ => "T-Rex installs only releases signed with its key. The signature is checked when you check for updates and again before installing.",
    };

    /// <summary>A newer version exists but this computer cannot install it through the updater: show the release page instead.</summary>
    public static bool UpdateOffersManualDownload(UpdateInfo? update) => update is { Available: false, ManualDownloadUrl.Length: > 0 };

    private Control Backup()
    {
        var includeProjects = new CheckBox { Content = "Include project list and project settings in export and import", IsChecked = true };
        return Kit.Column(10,
            Kit.SectionHeader("Backup and import", "Settings files contain no tokens or passwords. Export writes a file you choose, for moving settings to another computer. This page makes two different kinds of copy: a restore point kept on this computer, and a backup you keep somewhere else. The rows below say what each one is for."),
            includeProjects,
            RestorePointRow(),
            BackupRow(),
            Kit.Wrap(
                Kit.Button("Export settings...", async () =>
                {
                    var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export T-Rex settings", SuggestedFileName = "trex-settings.json", DefaultExtension = "json" });
                    if (file?.TryGetLocalPath() is not { } path) return;
                    Workspace.Core.SettingsStore.ExportTo(path, includeProjects.IsChecked == true, Workspace.Core.Skills.Installed().Select(skill => skill.Id));
                    Window.Toast("Settings exported", Path.GetFileName(path), ToastKind.Success);
                }, "", Icons.Download),
                Kit.Button("Import settings...", async () =>
                {
                    var files = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import T-Rex settings", FileTypeFilter = [new FilePickerFileType("T-Rex settings") { Patterns = ["*.json"] }] });
                    if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                    try
                    {
                        var preview = Workspace.Core.SettingsStore.PreviewImport(path, includeProjects.IsChecked == true);
                        if (preview.Changes.Count == 0) { await Window.Dialogs.MessageAsync("Nothing to import", "This file would not change any setting."); return; }
                        var changes = "This import changes:\n" + string.Join("\n", preview.Changes.Take(20))
                            + (preview.Changes.Count > 20 ? $"\nand {preview.Changes.Count - 20} more." : "")
                            + "\n\nPermission settings are included above. A restore point of your current settings is saved first.";
                        if (!await Window.ConfirmAsync("Import these settings?", changes, "Import", "Cancel")) return;
                        var skills = Workspace.Core.SettingsStore.ApplyImport(preview);
                        Workspace.Core.ReloadSettings();
                        App.ApplyBackground(Workspace.Settings.BackgroundStyle);
                        App.ApplyTheme(Workspace.Settings.Theme);
                        App.ApplyTextScale(Workspace.Settings.TextScale);
                        var missing = skills.Except(Workspace.Core.Skills.Installed().Select(skill => skill.Id)).ToList();
                        await Window.Dialogs.MessageAsync("Settings imported", "A restore point of your previous settings was saved first." + (missing.Count > 0 ? $"\nThe export also lists skills you do not have yet: {string.Join(", ", missing)}. Install them from Skills." : ""));
                        Show();
                    }
                    catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException) { await Window.Dialogs.MessageAsync("Import failed", "Nothing was imported; your settings are unchanged.\n\n" + ex.Message); }
                }, "", Icons.External)));
    }

    /// <summary>
    /// The copy kept beside the data. It is called a restore point because that is all it is: it undoes a bad change, and it
    /// is on the same disk as the thing it protects.
    /// </summary>
    private Control RestorePointRow()
    {
        var newest = Workspace.Core.SettingsStore.NewestRestorePoint();
        var description = newest is { } when
            ? $"A copy kept in T-Rex's own folder on this computer, newest from {when.LocalDateTime: d MMM yyyy, HH:mm}. It undoes a change you regret. It does not survive losing this computer."
            : "No restore point yet. A restore point is a copy kept in T-Rex's own folder on this computer, for undoing a change you regret. It does not survive losing this computer.";
        return Kit.SettingRow("Restore points", description,
            Kit.Wrap(
                Kit.Button("Save a restore point", () =>
                {
                    var folder = Workspace.Core.SettingsStore.Backup("manual");
                    Window.Toast(folder is null ? "Could not save a restore point" : "Restore point saved",
                        folder is null ? "See Diagnostics." : Trex.Core.Runtime.Redactor.ForReading(folder), folder is null ? ToastKind.Error : ToastKind.Success);
                    Show();
                }, "", Icons.Shield),
                Kit.Button("Open restore points folder", () => { Directory.CreateDirectory(Workspace.Core.Platform.Paths.Backups); Workspace.Core.Platform.OpenPath(Workspace.Core.Platform.Paths.Backups); }, "subtle", Icons.Folder)));
    }

    /// <summary>A copy written where the person chooses, with the date and place of the last one always shown.</summary>
    private Control BackupRow()
    {
        var last = Workspace.Settings.LastBackupAt is { } at && Workspace.Settings.LastBackupPath.Length > 0
            ? $"Last backup: {at.LocalDateTime: d MMM yyyy, HH:mm} · {Trex.Core.Runtime.Redactor.ForReading(Workspace.Settings.LastBackupPath)}"
            : "No backup taken yet. A backup is a copy kept somewhere this computer's failure cannot reach: a folder you choose, a drive, or a file you keep.";
        return Kit.SettingRow("Backup", last, Kit.Button("Back up to a folder you choose...", () => _ = BackUpToFolderAsync(), "", Icons.Shield));
    }

    private async Task BackUpToFolderAsync()
    {
        IStorageFolder? start = null;
        try { start = await Window.StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Documents); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { start = null; }
        var folders = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose where to keep the backup", AllowMultiple = false, SuggestedStartLocation = start });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        var written = Workspace.Core.SettingsStore.BackupTo(folder);
        if (written is null) { Window.Toast("Backup failed", "See Diagnostics.", ToastKind.Error); return; }
        Workspace.Settings.LastBackupAt = DateTimeOffset.Now;
        Workspace.Settings.LastBackupPath = written;
        Workspace.SaveSettings();
        Window.Toast("Backup saved", Trex.Core.Runtime.Redactor.ForReading(written), ToastKind.Success);
        Show();
    }

    private Control Advanced()
    {
        var safeMode = Workspace.Core.SafeMode;
        var restart = Kit.Button(safeMode ? "Restart normally" : "Restart in safe mode",
            () => RestartWithMode(!safeMode), "", Icons.Shield);
        return Kit.Column(8,
            Kit.SectionHeader("Performance"),
            Kit.SettingRow("T-Rex data folder", Trex.Core.Runtime.Redactor.ForReading(Workspace.Core.Platform.Paths.DataRoot), Kit.Button("Open", () => Workspace.Core.Platform.OpenPath(Workspace.Core.Platform.Paths.DataRoot), "subtle", Icons.Folder)),
            Kit.SettingRow("Logs", Trex.Core.Runtime.Redactor.ForReading(Workspace.Core.Platform.Paths.LogsRoot), Kit.Button("Open", () => { Directory.CreateDirectory(Workspace.Core.Platform.Paths.LogsRoot); Workspace.Core.Platform.OpenPath(Workspace.Core.Platform.Paths.LogsRoot); }, "subtle", Icons.Folder)),
            Kit.SettingRow("Safe mode", safeMode ? "Safe mode is active. Restart normally to use third-party skills again."
                : "Start once with third-party skills off and only the agents built into T-Rex. Your preferences are kept.", restart),
            Kit.SettingRow("Agent routing and limits", "Manage model selection, request timeouts and parallel work.",
                Kit.Button("Open AI Team", () => Window.Navigate("agents"), "subtle", Icons.External)));
    }

    private void RestartWithMode(bool safeMode)
    {
        if (Workspace.IsRunning || App.HasRunningRequests)
        {
            Window.Toast("A request is running", "Finish or cancel running requests before restarting T-Rex.", ToastKind.Info);
            return;
        }
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            Program.SetRestartMode(safeMode);
            lifetime.Shutdown();
        }
    }

    private Control Diagnostics()
    {
        var report = Workspace.Core.DiagnosticsReport(Workspace.Scan);
        var text = Kit.Selectable(report, "mono");
        var repairOutput = Kit.Column(4);
        repairOutput.IsVisible = false;
        return Kit.Column(10,
            Kit.SectionHeader("Diagnostics", "Share this when asking for help. Tokens, passwords and your user name are removed."),
            Kit.Wrap(
                Kit.Button("Copy diagnostics", () => _ = Window.CopyAsync(report), "primary", Icons.Copy),
                Kit.Button("Repair T-Rex", async () =>
                {
                    var actions = await Task.Run(() => Workspace.Core.Repair());
                    repairOutput.Children.Clear();
                    repairOutput.IsVisible = true;
                    foreach (var action in actions)
                        repairOutput.Children.Add(Kit.Row(8, Kit.Badge(action.Status, action.Status switch { "OK" => Tone.Success, "FIXED" => Tone.Info, "FAILED" => Tone.Danger, _ => Tone.Neutral }), Kit.Text($"{action.Area}: {action.Detail}", "small")));
                    await Workspace.ScanAsync();
                }, "", Icons.Refresh, "Fixes T-Rex's own files and settings. Never changes your agents."),
                Kit.Button("Scan again", () => _ = Workspace.ScanAsync(), "subtle", Icons.Search)),
            repairOutput,
            Kit.Panel(text));
    }
}
