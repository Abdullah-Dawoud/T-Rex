using Trex.Core.Connections;
using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class ConnectionsPage
{
    private Control BuildGraphifyPanel()
    {
        var body = Kit.Column(8);
        var status = Kit.Text("", "small");
        var busy = false;
        var sections = new SectionExpansion();
        void Rebuild()
        {
            var project = Workspace.Project;
            var extension = Workspace.Core.Graphify;
            var installed = extension.Installed;
            body.Children.Clear();
            body.Children.Add(Kit.Text("Graphify", "subtitle"));
            body.Children.Add(Kit.Text("Optional: let T-Rex index this project's code so the AI can search it. Everything else works without it.", "small"));
            var packageState = installed is null ? extension.HasInstallRecord ? "Missing files · reinstall available" : "Available"
                : installed.Version == GraphifyExtension.Version ? $"Installed · {installed.Version}" : $"Update available · installed {installed.Version}";
            body.Children.Add(Kit.Text(packageState + (installed is not null && project is not null
                ? project.GraphifyEnabled ? " · Enabled for project" : " · Disabled for project" : ""), "caption"));
            body.Children.Add(Kit.Text("Source · Graphify Labs / PyPI · Requires uv and Python", "caption"));
            var allowed = !Workspace.Core.Skills.SafeMode && Workspace.Settings.Permissions.ReadFiles;
            if (installed is not null && project is { GraphifyEnabled: true })
                body.Children.Add(Kit.Text(!allowed || !Workspace.Settings.Permissions.McpTools ? "Agent access blocked by file or tool permissions."
                    : !project.GraphifyAgentAccess ? "Agent access is off for this project."
                    : extension.ServerFor(project) is null ? "Agent access enabled. Build the project index and check the tool installation."
                    : "Project index and tool command found. Agent calls still require a working connection.", "small"));
            var actions = Kit.Wrap();
            async Task RunAsync(Func<Task> action)
            {
                if (busy) return;
                busy = true; actions.IsEnabled = false;
                status.Text = "Working…";
                try { await action(); Workspace.NotifyConnectionsChanged(); status.Text = ""; }
                catch (OperationCanceledException) { status.Text = "Cancelled"; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InstallFailedException or HttpRequestException)
                { status.Text = Redactor.Redact(ex.Message); }
                finally { busy = false; Rebuild(); }
            }
            if (installed is null || installed.Version != GraphifyExtension.Version)
            {
                var needsUv = !extension.HasUv;
                if (needsUv) body.Children.Add(Kit.Text("Setup can download uv and Graphify into this T-Rex profile. uv installs Python if needed.", "small"));
                if (!allowed || !Workspace.Settings.Permissions.Network)
                    body.Children.Add(Kit.Text("Setup requires file reads, network access, and normal mode.", "caption"));
                var install = Kit.Button(needsUv ? "Set up Graphify and uv…" : installed is null ? "Install Graphify…" : "Update Graphify…", async () =>
                {
                    var prerequisites = needsUv ? Workspace.Core.Dependencies.Describe("uv") + " " : "";
                    if (!await Window.ConfirmAsync("Set up Graphify?", prerequisites + $"Download Graphify {GraphifyExtension.Version} from PyPI into this T-Rex profile. {Trex.Core.Integrations.ToolFits.ForExtension("graphify", Computer).Line} Track setup in Downloads.", "Continue", "Cancel")) return;
                    await RunAsync(async () =>
                    {
                        if (!AllowedSetup()) throw new InvalidOperationException("Graphify setup requires file reads, network access, and normal mode.");
                        if (!extension.HasUv) await Workspace.Core.Dependencies.InstallAsync("uv", null, CancellationToken.None);
                        if (!AllowedSetup()) throw new InvalidOperationException("Graphify setup permission changed. Review permissions and retry.");
                        await extension.InstallAsync(CancellationToken.None);
                    });
                }, "subtle");
                install.IsEnabled = allowed && Workspace.Settings.Permissions.Network;
                actions.Children.Add(install);
            }
            if (installed is not null)
            {
                actions.Children.Add(Kit.Button("Uninstall…", async () =>
                {
                    if (await Window.ConfirmAsync("Uninstall Graphify?", "Remove T-Rex's managed Graphify package. Project indexes, memory and external installs are retained.", "Uninstall", "Cancel"))
                        await RunAsync(() => extension.UninstallAsync(CancellationToken.None));
                }, "subtle"));
                if (project is not null && allowed)
                {
                    actions.Children.Add(Kit.Button(project.GraphifyEnabled ? "Disable for project" : "Enable for project", () =>
                    {
                        project.GraphifyEnabled = !project.GraphifyEnabled;
                        Workspace.SaveProject(project);
                        Rebuild();
                    }, "subtle"));
                    if (project.GraphifyEnabled)
                    {
                        var index = extension.IndexState(project.Path);
                        body.Children.Add(Kit.Text(index switch
                        {
                            GraphifyIndexState.Ready => "Project index readable",
                            GraphifyIndexState.Invalid => "Saved index unreadable. Rebuild keeps a copy of the old index.",
                            GraphifyIndexState.TooLarge => "Index exceeds the in-app preview limit. CLI queries remain available.",
                            _ => "Project graph has not been indexed",
                        }, "caption"));
                        actions.Children.Add(Kit.Button(index == GraphifyIndexState.Invalid ? "Rebuild project index" : "Index project", () => _ = RunAsync(
                            () => extension.IndexAsync(project.Path, CancellationToken.None)), "subtle"));
                        var open = Kit.Button("Open code graph", () =>
                        {
                            Window.SetPanelOpen(true);
                            Window.WorkspacePanel.OpenToolTab("Graphify", BuildGraphifyQuery(project.Path));
                        }, "subtle");
                        open.IsEnabled = index is GraphifyIndexState.Ready or GraphifyIndexState.TooLarge;
                        actions.Children.Add(open);
                        var agentAccess = new CheckBox { Content = "Allow project agents to query this graph through a connected tool", IsChecked = project.GraphifyAgentAccess };
                        agentAccess.IsCheckedChanged += (_, _) =>
                        {
                            project.GraphifyAgentAccess = agentAccess.IsChecked == true;
                            Workspace.SaveProject(project);
                        };
                        var automatic = new CheckBox { Content = "Refresh graph when project files change", IsChecked = project.GraphifyAutoIndex };
                        automatic.IsCheckedChanged += (_, _) =>
                        {
                            project.GraphifyAutoIndex = automatic.IsChecked == true;
                            Workspace.SaveProject(project);
                        };
                        body.Children.Add(sections.Build(project.Path, "Project and tool settings", Kit.Column(6, automatic, agentAccess,
                            Kit.Text("Agents may send graph results to their selected provider.", "caption"))));
                    }
                }
                else body.Children.Add(Kit.Text("Open a project and allow file reads to index its code.", "caption"));
            }
            actions.Children.Add(Kit.Button("Project memory", () => Window.Navigate("memory"), "link"));
            body.Children.Add(actions);
            body.Children.Add(status);
        }
        Rebuild();
        Workspace.ProjectChanged += Rebuild;
        Workspace.SettingsChanged += Rebuild;
        return body;

        bool AllowedSetup() => !Workspace.Core.Skills.SafeMode && Workspace.Settings.Permissions.ReadFiles && Workspace.Settings.Permissions.Network;
    }

    private Control BuildGraphifyQuery(string projectPath)
    {
        var query = new TextBox { PlaceholderText = "Find a symbol or relationship" };
        var result = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var graphView = Kit.Column(8);
        bool CanRead() => Workspace.Project is { GraphifyEnabled: true } project && project.Path == projectPath
            && !Workspace.Core.Skills.SafeMode && Workspace.Settings.Permissions.ReadFiles && Workspace.Core.Graphify.Installed is not null;
        async Task BrowseAsync()
        {
            graphView.Children.Clear();
            if (!CanRead()) { graphView.Children.Add(Kit.Text("Open and enable Graphify for this project.", "small")); return; }
            try
            {
                var graph = await Task.Run(() => Workspace.Core.Graphify.OpenGraph(projectPath));
                if (!CanRead()) return;
                ShowMatches(graph);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or System.Text.Json.JsonException
                or InvalidOperationException or KeyNotFoundException) { graphView.Children.Add(Kit.Text(Redactor.Redact(ex.Message), "small")); }
        }
        void ShowMatches(GraphifyGraph graph)
        {
            graphView.Children.Clear();
            if (!CanRead()) return;
            var matches = graph.Search(query.Text?.Trim() ?? "").ToArray();
            foreach (var match in matches)
                graphView.Children.Add(Kit.Button(match.Label, () => ShowSymbol(graph, match), "subtle", tooltip: match.File + " " + match.Location));
            if (matches.Length == 0) graphView.Children.Add(Kit.Text("No matching symbols.", "small"));
        }
        void ShowSymbol(GraphifyGraph graph, GraphifySymbol symbol)
        {
            graphView.Children.Clear();
            if (!CanRead()) return;
            graphView.Children.Add(Kit.Button("Back to symbols", () => ShowMatches(graph), "link"));
            graphView.Children.Add(Kit.Card(Kit.Column(4, Kit.Text(symbol.Label, "subtitle"), Kit.Text(symbol.File + " " + symbol.Location, "caption"))));
            var neighbors = graph.Neighbors(symbol);
            foreach (var link in neighbors.Take(40))
            {
                var title = $"{link.Symbol.Label} ({(link.Incoming ? "in" : "out")})";
                graphView.Children.Add(Kit.Card(Kit.Column(3, Kit.Button(title, () => ShowSymbol(graph, link.Symbol), "link"),
                    Kit.Text($"{link.Relation} · {link.Confidence} · {link.Source}", "caption"))));
            }
            if (neighbors.Count > 40) graphView.Children.Add(Kit.Text($"Showing 40 of {neighbors.Count} relationships.", "caption"));
        }
        var tabs = new TabControl { ItemsSource = new[]
        {
            new TabItem { Header = "Relationships", Content = new ScrollViewer { Content = graphView } },
            new TabItem { Header = "Query results", Content = result },
        }, SelectedIndex = 0 };
        var search = Kit.Button("Query graph", async () =>
        {
            if (string.IsNullOrWhiteSpace(query.Text)) return;
            tabs.SelectedIndex = 1;
            if (!CanRead())
            {
                result.Text = "Open and enable Graphify for this project.";
                return;
            }
            try
            {
                var answer = await Workspace.Core.Graphify.QueryAsync(projectPath, query.Text.Trim(), CancellationToken.None);
                if (CanRead()) result.Text = answer;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { result.Text = Redactor.Redact(ex.Message); }
        }, "primary");
        var view = new DockPanel { Children = { DockTop(Kit.Column(6, Kit.Text(Path.GetFileName(projectPath), "subtitle"), query,
            Kit.Wrap(Kit.Button("Find symbols", async () => { tabs.SelectedIndex = 0; await BrowseAsync(); }, "subtle"), search))), tabs } };
        view.Loaded += async (_, _) => await BrowseAsync();
        void Clear() { if (!CanRead()) { graphView.Children.Clear(); result.Text = ""; } }
        view.AttachedToVisualTree += (_, _) => Workspace.ProjectChanged += Clear;
        view.DetachedFromVisualTree += (_, _) => Workspace.ProjectChanged -= Clear;
        return view;
    }

    private static Control DockTop(Control control)
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    private Control BuildSkillScannerPanel()
    {
        var scanner = Workspace.Core.SkillScanner;
        var status = Kit.Text("", "caption");
        var actions = Kit.Wrap();
        // The switch lives on the Skills page, where a skill is added; this panel says where it is and what it is set to.
        var automatic = Kit.Text("", "caption");
        void RefreshScanner()
        {
            var installed = scanner.Installed;
            actions.Children.Clear();
            status.Text = installed is null ? "Not installed" : $"Installed · {installed.Version}";
            automatic.Text = Workspace.Settings.AutoScanSkills
                ? "Scanning before installation is on. Change it on the Skills page, under Add your own."
                : "Scanning before installation is off. Turn it on from the Skills page, under Add your own.";
            async Task ChangeAsync(Func<Task> change)
            {
                actions.IsEnabled = false;
                status.Text = "Working…";
                try
                {
                    await change();
                    // A retry that worked clears the mark the card was carrying.
                    Workspace.Core.Settings.ToolInstallFailures.Remove(CiscoSkillScanner.Id);
                    Workspace.SaveSettings();
                    RefreshScanner();
                }
                catch (OperationCanceledException) { status.Text = "Cancelled"; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InstallFailedException)
                {
                    // The panel's line alone dies with the panel, and a person who folds it believed nothing had happened. The failure is kept where
                    // the Tools row reads it, and said once in a toast.
                    var text = Redactor.Redact(ex.Message);
                    status.Text = text;
                    Workspace.Core.Settings.ToolInstallFailures[CiscoSkillScanner.Id] = text;
                    Workspace.SaveSettings();
                    Window.Toast("Scanner install failed", "It did not finish. The Tools row keeps saying so until a retry works.", ToastKind.Error);
                    Workspace.NotifyConnectionsChanged();
                }
                finally { actions.IsEnabled = true; }
            }
            if (installed is null || installed.Version != CiscoSkillScanner.Version)
            {
                var install = Kit.Button(installed is null ? "Install" : "Update",
                    () => _ = ChangeAsync(() => scanner.InstallAsync(CancellationToken.None)), "subtle");
                install.IsEnabled = Workspace.Settings.Permissions.Network && !Workspace.Core.Skills.SafeMode;
                actions.Children.Add(install);
            }
            if (installed is not null)
                actions.Children.Add(Kit.Button("Uninstall…", async () =>
                {
                    if (await Window.ConfirmAsync("Uninstall Cisco Skill Scanner?", "Remove T-Rex's managed scanner. Installed skills are retained.", "Uninstall", "Cancel"))
                        await ChangeAsync(() => scanner.UninstallAsync(CancellationToken.None));
                }, "subtle"));
        }
        RefreshScanner();
        return Kit.Column(8, status,
            Kit.Text("Local static analysis of staged skill files. The scan does not run skill code or use cloud analyzers.", "small"), automatic, actions);
    }
}
