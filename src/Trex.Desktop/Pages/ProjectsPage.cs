using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;

namespace Trex.Desktop.Pages;

/// <summary>Projects and their own settings: team, routing, file-change policy, trust, ignored folders, instructions and skills.</summary>
public sealed class ProjectsPage(MainWindow window) : AppPage(window)
{
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly ContentControl _detail = new();
    private string? _selected;
    private readonly SectionExpansion _sections = new();

    public override string Id => "projects";
    public override string Title => "Projects";
    public override string Icon => Icons.Folder;

    protected override Control Build()
    {
        Workspace.ProjectChanged += () => { _selected = Workspace.Project?.Path; Refresh(); };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*"), ColumnSpacing = 20 };
        // One way to open a folder per screen. While nothing is open the empty state carries the button, where the person reads
        // what to do; the page's own button appears once a project is open and the empty state is gone.
        var open = Kit.Button("Open project folder...", () => _ = Window.PickProjectAsync(), "primary", Icons.Plus);
        open.IsVisible = Workspace.Project is not null;
        Workspace.ProjectChanged += () => open.IsVisible = Workspace.Project is not null;
        grid.Children.Add(Kit.Column(12, open, _list));
        Grid.SetColumn(_detail, 1);
        grid.Children.Add(_detail);
        var page = Kit.Column(0, Kit.PageHeader("Projects", "Each project keeps its own agents and settings. Settings are stored on this computer, not in the project."), grid);
        var view = Kit.Page(page, 1200);
        view.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 820;
            grid.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("320,*");
            grid.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions("*");
            Grid.SetColumn(_detail, narrow ? 0 : 1);
            Grid.SetRow(_detail, narrow ? 1 : 0);
            grid.RowSpacing = 20;
        };
        // Cache the constructed tree before fallible data refresh runs in OnShown.
        // A failed Build must not strand the field-owned list in an uncached parent.
        return view;
    }

    public override void OnShown() => Refresh();

    public void ShowPermissionSettings(string path)
    {
        _selected = path;
        Refresh();
        if (_detail.GetLogicalDescendants().OfType<Expander>().FirstOrDefault(item => Equals(item.Header, "Project settings")) is { } permissions)
        {
            permissions.IsExpanded = true;
            permissions.BringIntoView();
        }
    }

    private void Refresh()
    {
        _list.Children.Clear();
        var profiles = Workspace.Core.SettingsStore.AllProjects().ToList();
        if (Workspace.Project is { } current && profiles.All(profile => profile.Path != current.Path)) profiles.Insert(0, current);
        // The folders T-Rex makes for the files of a chat without a project are not projects the person made; only the open one is listed.
        profiles.RemoveAll(profile => profile.Path != Workspace.Project?.Path && (profile.Name == "Conversation workspace" || Kit.ProjectName(profile.Name) != profile.Name));
        // Only a project the person opened or picked is shown. Falling back to the first saved project drew its settings, including
        // its permission switches, under a header that said there was no project.
        _selected ??= Workspace.Project?.Path;
        if (profiles.Count == 0)
        {
            _list.Children.Add(Kit.EmptyState(Icons.Folder, "No projects yet", "Open a project folder to start."));
            _list.Children.Add(Kit.Button("Open project folder...", () => _ = Window.PickProjectAsync(), "primary", Icons.Folder));
            _detail.Content = null;
            return;
        }
        foreach (var profile in profiles)
        {
            var exists = Directory.Exists(profile.Path);
            var isCurrent = Workspace.Project?.Path == profile.Path;
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 10),
                Content = Kit.Column(2,
                    Kit.Row(8, Kit.Text(Kit.ProjectName(profile.Name), "body"), isCurrent ? Kit.Badge("Current", Tone.Accent) : null, !exists ? Kit.Badge("Folder missing", Tone.Danger) : null, profile.Trusted ? Kit.Badge("Trusted", Tone.Success, Icons.Shield) : null),
                    Kit.Text(Trex.Core.Runtime.Redactor.ForReading(profile.Path), "caption").Trimmed(300)),
            };
            button.Classes.Add("nav");
            if (profile.Path == _selected) button.Classes.Add("active");
            var path = profile.Path;
            button.Click += (_, _) => { _selected = path; Refresh(); };
            AutomationProperties.SetName(button, Kit.ProjectName(profile.Name));
            _list.Children.Add(button);
        }
        if (_selected is not { } chosen || profiles.FirstOrDefault(profile => profile.Path == chosen) is not { } selected)
        {
            _detail.Content = NoProjectChosen();
            return;
        }
        _detail.Content = Detail(selected);
    }

    /// <summary>The page with nothing picked: it says what the page would act on, and offers the two ways to get there.</summary>
    private Control NoProjectChosen()
    {
        var folder = Kit.Button("Open a project folder...", () => _ = PickProjectAsync(), "primary", Icons.Folder);
        AutomationProperties.SetName(folder, "Open a project folder");
        return Kit.Column(12,
            Kit.EmptyState(Icons.Folder, "No project open", "These settings belong to one project at a time. Pick a project from the list to see and change its settings, or open a folder."),
            Kit.Wrap(folder));
    }

    private async Task PickProjectAsync()
    {
        if (await Window.PickFolderAsync("Open a project folder") is not { } path) return;
        Workspace.OpenProject(path);
        _selected = path;
        Refresh();
    }

    /// <summary>Asks for the project's folder and keeps every setting when the person picks it.</summary>
    private async Task FindFolderAsync(ProjectProfile profile)
    {
        if (await Window.PickFolderAsync("Find the project's folder") is not { } path) return;
        if (!Workspace.RepointProject(profile, path)) return;
        _selected = path;
        Refresh();
    }

    private Control Detail(ProjectProfile profile)
    {
        var exists = Directory.Exists(profile.Path);
        void Save() { Workspace.SaveProject(profile); }
        var header = Kit.Column(4, Kit.Text(Kit.ProjectName(profile.Name), "title"), Kit.Text(Trex.Core.Runtime.Redactor.ForReading(profile.Path), "small"));
        var remove = Kit.Button("Remove from list", async () =>
        {
            if (!await Window.ConfirmAsync($"Remove {System.IO.Path.GetFileName(profile.Path)} from T-Rex?", "Only T-Rex's settings for it are removed. The folder and its files are not touched.", "Remove", "Cancel")) return;
            Workspace.Core.SettingsStore.RemoveProject(profile.Path);
            _selected = null;
            Refresh();
        }, "subtle danger", Icons.Trash);
        // A folder that moved or was deleted leaves nothing to open, so the only useful action is pointing T-Rex at it again.
        var open = !exists
            ? Kit.Wrap(Kit.Button("Find this folder again...", () => _ = FindFolderAsync(profile), "primary", Icons.Folder), remove)
            : Kit.Wrap(
                Workspace.Project?.Path == profile.Path ? null : Kit.Button("Open project", () => Workspace.OpenProject(profile.Path), "primary", Icons.Folder),
                Workspace.Project?.Path == profile.Path ? null : Kit.Button("Open in a new window", () => Workspace.OpenProjectInNewWindow(profile.Path), "", Icons.External),
                Kit.Button($"Show in {Workspace.Core.Platform.FileManagerName}", () => Workspace.Core.Platform.RevealInFileManager(profile.Path), "", Icons.External),
                Workspace.Project?.Path == profile.Path
                    ? Kit.Button("Open terminal here", () => { Window.SetPanelOpen(true); Window.WorkspacePanel.OpenTerminal(); }, "", Icons.Keyboard)
                    : Kit.Button("Open project for terminal", () => Workspace.OpenProject(profile.Path), "", Icons.Keyboard),
                OpenInIde(profile.Path),
                remove);

        var teams = new List<(string, string)> { ("", "Use the global choice") };
        teams.AddRange(Workspace.Settings.Teams.Select(team => (team.Id, team.Name)));
        var routing = new List<(RoutingPreset?, string)> { (null, "Use the global choice") };
        routing.AddRange(Enum.GetValues<RoutingPreset>().Where(item => item != RoutingPreset.Custom).Select(preset => ((RoutingPreset?)preset, Router.Title(preset))));
        var instructions = new TextBox { Text = profile.Instructions, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 90, PlaceholderText = "For example: Use British English. Never touch the migrations folder." };
        AutomationProperties.SetName(instructions, "Project instructions");
        instructions.LostFocus += (_, _) => { profile.Instructions = instructions.Text ?? ""; Save(); };
        var ignored = new TextBox { Text = string.Join(", ", profile.IgnoredFolders), PlaceholderText = "e.g. data, fixtures/large" };
        AutomationProperties.SetName(ignored, "Ignored folders");
        ignored.LostFocus += (_, _) => { profile.IgnoredFolders = (ignored.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); Save(); };

        var settings = Kit.Column(4,
            Kit.SettingRow("Agents", "This project can use its own enabled agents.", AgentChoices(profile)),
            _sections.Build(profile.Path + "/models", "Models and providers for this project", ProjectModelChoices(profile)),
            Kit.SettingRow("Team", "Which agents work on this project.", Kit.Combo(teams, profile.Team, value => { profile.Team = value; Save(); })),
            Kit.SettingRow("How work is shared", "Which preset this project uses. Overrides the one chosen on AI Team.", Kit.Combo(routing, profile.Routing, value => { profile.Routing = value; Save(); })),
            Kit.SettingRow("Let agents change files", "Off = agents can read and advise, but not edit.", Toggle(profile.AllowWrites ?? true, value => { profile.AllowWrites = value; Save(); })),
            Kit.SettingRow("Auto-approve workspace writes", "Applies when \"Approve safe workspace changes automatically\" is chosen in Permissions. Commands and external actions keep their approval rules.",
                Toggle(profile.AlwaysApproveSafeWorkspace, value => { profile.AlwaysApproveSafeWorkspace = value; Save(); })),
            Kit.SettingRow("Trusted project", "Agents in this folder read, write and run commands without asking each time. A Git snapshot is still taken first.", Toggle(profile.Trusted, value => { profile.Trusted = value; Save(); })),
            Kit.SettingRow("Cloud services notice", "T-Rex has told you which cloud services receive this project's data. Turn this off to be told again before the next request that sends data; the notice also needs \"Explain cloud use before the first request in a project\" on in Settings.", Toggle(profile.CloudUseAcknowledged, value => { profile.CloudUseAcknowledged = value; Save(); })),
            Kit.Divider(),
            Kit.Text("Instructions for every agent", "body"), instructions,
            Kit.Text("Folders agents and T-Rex should ignore (dependency and build folders are already ignored)", "body"), ignored,
            Kit.Divider(),
            SkillChoices(profile));

        var agentNames = (profile.PreferredAgents.Count > 0 ? profile.PreferredAgents : Workspace.Settings.EnabledAgents)
            .Select(id => Workspace.Core.Registry.Get(id)?.Name ?? id).ToList();
        var recent = Workspace.Core.Sessions.List(profile.Path).Where(item => !Trex.Core.Sessions.SessionThreads.IsThread(item)).Take(3).ToList();
        var work = Kit.Column(8, Kit.Text("Recent AI work", "subtitle"));
        foreach (var session in recent)
        {
            var id = session.Id;
            // A summary of a project's recent work that cannot say how any of it ended is not a summary: the row carries
            // the run's own word, from the same set every other surface uses.
            work.Children.Add(Kit.Button(session.Title + " · " + Trex.Core.Sessions.SessionStatusText.Label(session.Status),
                () => { Window.Navigate("sessions"); Window.Page<SessionsPage>("sessions").Select(id); }, "subtle"));
        }
        if (recent.Count == 0) work.Children.Add(Kit.Text("No work yet. Ask T-Rex to start a task in this project.", "small"));
        var memory = Kit.Column(6, Kit.Text("Important knowledge", "subtitle"));
        try
        {
            var project = Workspace.Core.Memory.Project(profile.Path);
            var records = Workspace.Core.Memory.Search(Trex.Core.Memory.MemoryGrant.User(project.Id) with { ReadGlobal = false }, "", 3);
            foreach (var record in records) memory.Children.Add(Kit.Text(Kit.Excerpt(record.Record.Content, 180), "small"));
            if (records.Count == 0) memory.Children.Add(Kit.Text("No saved project knowledge yet.", "small"));
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        { memory.Children.Add(Kit.Text("Memory is unavailable. You can continue working from current files.", "small")); }
        return Kit.Column(16, header, !exists ? Kit.Badge("This folder no longer exists. Remove it or restore the folder.", Tone.Danger) : null,
            Kit.Wrap(Kit.Button("Ask T-Rex", () => { Workspace.OpenProject(profile.Path); Window.Navigate("home"); Window.Page<HomePage>("home").FocusComposer(); }, "primary", Icons.Send),
                // It used to promise "Continue previous work" and then open a new message, or drop the person into whatever old chat
                // the project remembered. It now says what it does.
                Kit.Button("Start in Home", () => { Workspace.OpenProject(profile.Path); Window.Navigate("home"); Window.Page<HomePage>("home").SetRequest("Review recent project work and current files, then help me continue. Ask before making changes."); }, "subtle",
                    Icons.Send, "Opens this project in Home with a new message. It does not reopen the previous chat.")),
            // A label with nothing after it reads as a broken line: name the choice in force, or leave the line out.
            agentNames.Count > 0 ? Kit.Text("AI: " + string.Join(", ", agentNames), "small") : null,
            Kit.Button("View available tools", () => { Workspace.OpenProject(profile.Path); Window.Navigate("connections"); }, "subtle"),
            work, memory,
            // The settings come first: this expander is named for them. With the buttons on top, opening it showed three or four
            // buttons and pushed every switch below the fold, which reads as a settings panel with no settings in it.
            _sections.Build(profile.Path + "/settings", "Project settings", Kit.Column(12, settings, Kit.Divider(), open)));
    }

    private static ToggleSwitch Toggle(bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsChecked = value, OnContent = "On", OffContent = "Off" };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        return toggle;
    }

    private Control AgentChoices(ProjectProfile profile)
    {
        var global = Workspace.Settings.EnabledAgents;
        var all = new CheckBox { Content = "Use globally enabled agents", IsChecked = profile.PreferredAgents.Count == 0 };
        var boxes = Workspace.Core.Registry.Adapters.Select(adapter => new CheckBox
        {
            Content = adapter.Name, Tag = adapter.Id, IsChecked = (profile.PreferredAgents.Count == 0 ? global : profile.PreferredAgents).Contains(adapter.Id),
            IsEnabled = profile.PreferredAgents.Count > 0,
        }).ToList();
        void Save()
        {
            profile.PreferredAgents = all.IsChecked == true ? [] : boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
            foreach (var box in boxes) box.IsEnabled = all.IsChecked != true;
            Workspace.SaveProject(profile);
        }
        all.IsCheckedChanged += (_, _) => Save();
        foreach (var box in boxes) box.IsCheckedChanged += (_, _) => Save();
        return Kit.Column(5, all, Kit.Wrap(boxes.Cast<Control?>().ToArray()));
    }

    private Control ProjectModelChoices(ProjectProfile profile)
    {
        var column = Kit.Column(8);
        var ids = profile.PreferredAgents.Count > 0 ? profile.PreferredAgents : Workspace.Settings.EnabledAgents;
        foreach (var id in ids)
        {
            if (Workspace.Core.Registry.Get(id) is not { } adapter) continue;
            var options = Workspace.ModelOptions(id, profile);
            var name = options.Model.Length > 0 ? options.Model : "Auto";
            var provider = Workspace.Core.ProviderFor(id, profile)?.Name ?? adapter.Provider;
            var inherited = !profile.AgentOptions.ContainsKey(id);
            column.Children.Add(Kit.SettingRow(adapter.Name, $"{name} · {provider}" + (inherited ? " · Global settings" : ""),
                Kit.Wrap(Kit.Button("Choose model", async () =>
                {
                    await ModelPicker.ShowAsync(Window, Workspace, [adapter], profile);
                    Refresh();
                }, "subtle"),
                inherited ? null : Kit.Button("Use global settings", () =>
                {
                    profile.AgentOptions.Remove(id);
                    Workspace.SaveProject(profile);
                    Refresh();
                }, "subtle"))));
        }
        return column.Children.Count > 0 ? column : Kit.Text("Enable an agent first.", "small");
    }

    private Control? OpenInIde(string path)
    {
        var ide = Workspace.Scan?.Ides.FirstOrDefault(item => item.Status == AgentStatus.DetectedUnsupported && item.Id is "vscode" or "cursor" or "zed" or "windsurf" && item.Location.Length > 0);
        if (ide is null) return null;
        return Kit.Button($"Open in {ide.Name}", () =>
        {
            try
            {
                var psi = ide.Location.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                    ? new System.Diagnostics.ProcessStartInfo("/usr/bin/open") { ArgumentList = { "-a", ide.Location, path } }
                    : new System.Diagnostics.ProcessStartInfo(ide.Location) { ArgumentList = { path } };
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
            catch (Exception ex) { Window.Toast("Could not open the editor", ex.Message, ToastKind.Error); }
        }, "", Icons.External);
    }

    private Control SkillChoices(ProjectProfile profile)
    {
        var installed = Workspace.Core.Skills.Installed();
        var column = Kit.Column(6, Kit.Text("Skills for this project", "body"));
        if (installed.Count == 0) { column.Children.Add(Kit.Text("No skills installed. Browse Skills to add some.", "small")); return column; }
        var all = new CheckBox { Content = "Use all enabled skills", IsChecked = profile.Skills is null };
        var boxes = installed.Select(skill => new CheckBox { Content = skill.Manifest.Name, Tag = skill.Id, IsChecked = profile.Skills?.Contains(skill.Id) ?? true, IsEnabled = profile.Skills is not null }).ToList();
        void Save()
        {
            profile.Skills = all.IsChecked == true ? null : boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!).ToList();
            foreach (var box in boxes) box.IsEnabled = all.IsChecked != true;
            Workspace.SaveProject(profile);
        }
        all.IsCheckedChanged += (_, _) => Save();
        foreach (var box in boxes) { box.IsCheckedChanged += (_, _) => Save(); column.Children.Add(box); }
        column.Children.Insert(1, all);
        return column;
    }
}
