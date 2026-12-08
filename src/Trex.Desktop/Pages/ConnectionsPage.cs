using Trex.Core.Connections;
using Trex.Core.Teams;
using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Tools: the one place for everything T-Rex can use. Skills, MCP servers, connectors, GitHub projects,
/// programs on this computer and extensions are listed together (see <see cref="ToolsCatalog"/>) and managed
/// from one hub. Each type keeps its own install and management flow behind the same list.
/// </summary>
public sealed partial class ConnectionsPage(MainWindow window) : AppPage(window)
{
    private ConnectionUi? _ui;

    public override string Id => "connections";
    public override string Title => "Tools";
    public override string Icon => Icons.Plug;

    private ConnectionUi Ui => _ui ??= new ConnectionUi(Window);

    protected override Control Build()
    {
        Workspace.ConnectionsChanged += Refresh;
        Workspace.ScanChanged += Refresh;
        Workspace.SettingsChanged += Refresh;
        Workspace.ProjectChanged += Refresh;
        return BuildHub();
    }

    public override void OnShown() => Refresh();

    private void Refresh() => RefreshHub();

    private async Task ConnectCatalogAsync(string id)
    {
        try { await new ConnectWizard(Window).RunAsync(id); Refresh(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        { Window.Toast("Tool needs attention", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    private async Task TestServerAsync(string id)
    {
        try
        {
            var installed = Workspace.Core.Skills.Installed().First(s => s.Id == id);
            var spec = Workspace.Core.Skills.SpecFor(installed) ?? throw new InvalidOperationException("Complete setup first.");
            var result = await Workspace.Core.McpProbe.TestAsync(spec, CancellationToken.None);
            Workspace.Core.ConnectionChecks.RecordHandshake(new() { SkillId = installed.Id, Agent = "T-Rex MCP handshake",
                Ok = result.Ok, Message = result.Message, Configuration = ConnectionTester.Configuration(installed, spec) });
            Workspace.NotifyConnectionsChanged();
            await Window.Dialogs.MessageAsync(result.Ok ? "The tool responds" : "No answer from the tool", result.Message + " This checks the connection only. It has not been tested with an AI.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        { Window.Toast("Connection unavailable", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
    }

    // ------------------------------------------------ existing MCP servers

    private Control ExternalSection(IReadOnlyList<ExternalMcpServer> servers)
    {
        var list = Kit.Column(8);
        Kit.AddCapped(list, servers, 30, server =>
        {
            var captured = server;
            var summary = Kit.Text(Trex.Core.Runtime.Redactor.RedactPaths(server.Summary), "caption");
            summary.TextWrapping = TextWrapping.Wrap;
            var names = server.EnvNames.Concat(server.HeaderNames).ToList();
            var settings = server.HasSettings ? Kit.Text($"{names.Count} setting{(names.Count == 1 ? "" : "s")}: " + string.Join(", ", names.Take(4)) + (names.Count > 4 ? $" and {names.Count - 4} more" : "") + " (values stay in that file until you import)", "caption") : null;
            if (settings is not null) settings.TextWrapping = TextWrapping.Wrap;
            var reviewed = ReviewedMatch(server);
            var changed = McpConsent.ChangedFrom(server, Workspace.Settings.AcknowledgedMcp);
            var info = Kit.Column(2, Kit.Row(8, Kit.Text(server.Name, "body"), Kit.Badge("Found in " + server.Source, Tone.Info)), summary, settings,
                changed is null ? null : Kit.Badge("Changed since you approved it", Tone.Warning, Icons.Alert),
                reviewed is null ? null : Kit.Badge($"T-Rex has a reviewed, pinned version: {reviewed.Name}", Tone.Success, Icons.Shield));
            var actions = Kit.Wrap(
                reviewed is not null
                    ? Kit.Button("Use the reviewed version", () => _ = UseReviewedAsync(captured, reviewed.Id), "primary", Icons.Shield, "Installs T-Rex's reviewed entry instead of copying this configuration")
                    : Kit.Button("Import into T-Rex", () => _ = ImportAsync(captured), "primary", Icons.Download, "T-Rex provides it to enabled agents through its capability gateway"),
                reviewed is not null ? Kit.Button("Import as found", () => _ = ImportAsync(captured), "subtle", Icons.Download, "Copies this configuration exactly as it is on your computer") : null,
                Kit.Button("Leave it where it is", () => UseAsIs(captured), "subtle", tooltip: $"Keeps it in {server.Source} only and stops showing it here"),
                Kit.Button("View details", () => _ = DetailsAsync(captured), "subtle"));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            row.Children.Add(info);
            Grid.SetColumn(actions, 1);
            actions.MaxWidth = 420;
            row.Children.Add(actions);
            return Kit.Panel(new Border { Padding = new Thickness(12, 10), Child = row });
        });
        return Kit.Column(0, Kit.SectionHeader("Found other connected tools", $"{servers.Count} connected tool{(servers.Count == 1 ? "" : "s")} already set up in your other AI apps. Import one to use it with every AI here, or leave it where it is."), list);
    }

    /// <summary>A catalog MCP entry that starts the same package (for example @upstash/context7-mcp), if any.</summary>
    private Trex.Core.Skills.SkillManifest? ReviewedMatch(ExternalMcpServer server)
    {
        var words = server.Args.Append(server.Command).Append(server.Url).Select(Package).Where(word => word.Length > 3).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Workspace.Core.Skills.Catalog().Skills.FirstOrDefault(skill => skill.Mcp is { } mcp
            && (mcp.Url.Length > 0 && words.Contains(Package(mcp.Url)) || mcp.Args.Select(Package).Any(package => package.Length > 3 && words.Contains(package))));
    }

    /// <summary>Package name without version: "@scope/name@1.2" and "name==1.2" become "@scope/name" and "name".</summary>
    private static string Package(string value)
    {
        var text = value.Trim();
        var at = text.LastIndexOf('@');
        if (at > 0) text = text[..at];
        var equals = text.IndexOf("==", StringComparison.Ordinal);
        if (equals > 0) text = text[..equals];
        return text.TrimEnd('/');
    }

    private async Task UseReviewedAsync(ExternalMcpServer server, string skillId)
    {
        await Window.Page<SkillsPage>("skills").InstallByIdAsync(skillId);
        if (Workspace.Core.Skills.Installed().Any(skill => skill.Id == skillId))
        {
            Workspace.Settings.AcknowledgedMcp.Add(McpConsent.Entry(server.Key, McpConsent.Definition(server)));
            Workspace.SaveSettings();
        }
        Refresh();
    }

    private void UseAsIs(ExternalMcpServer server)
    {
        Workspace.Settings.AcknowledgedMcp.Add(McpConsent.Entry(server.Key, McpConsent.Definition(server)));
        Workspace.SaveSettings();
        // The toast used to describe only what the other tool does with the server. It now says that T-Rex uses it too, what will run, and that
        // it runs on this computer and sees the requests it is given.
        Window.Toast(server.Name, $"T-Rex gives it to your agents too: {Trex.Core.Runtime.Redactor.RedactPaths(server.Summary)} runs on this computer and sees what it is asked for. {server.Source} keeps its own copy.", ToastKind.Info);
        Refresh();
    }

    private Task DetailsAsync(ExternalMcpServer server)
    {
        var lines = Kit.Column(6,
            Fact("Found in", server.Source), Fact("File", Trex.Core.Runtime.Redactor.RedactPaths(server.ConfigPath)), Fact("Kind", server.Transport == "http" ? "Hosted (https)" : "Local command"),
            Fact(server.Transport == "http" ? "Address" : "Command", Trex.Core.Runtime.Redactor.RedactPaths(server.Summary)),
            Fact("Settings", server.HasSettings ? string.Join(", ", server.EnvNames.Concat(server.HeaderNames)) + " (values are not shown)" : "None"),
            McpConsent.ChangedFrom(server, Workspace.Settings.AcknowledgedMcp) is { } approved
                ? Fact("Changed since you approved it", "Was: " + Trex.Core.Runtime.Redactor.RedactPaths(approved) + "\nNow: " + Trex.Core.Runtime.Redactor.RedactPaths(McpConsent.Definition(server)))
                : null);
        return Window.Dialogs.ShowAsync(server.Name, lines, ["Close"]);
    }

    private static Control Fact(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*"), ColumnSpacing = 8 };
        grid.Children.Add(Kit.Text(label, "caption"));
        var text = Kit.Selectable(value, "small");
        text.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>
    /// Copies the server into T-Rex. Settings (tokens, keys) are copied into the
    /// system key store only after the user sees their names and agrees; otherwise
    /// the server is imported without them and asks for them later.
    /// </summary>
    internal const string UnknownSettingsSource =
        "T-Rex cannot tell which part of that file this tool's settings come from, so it imports the tool without them. Add its token or settings under Connected tools.";

    private async Task ImportAsync(ExternalMcpServer server)
    {
        // Settings are copied only from the exact section the server was read from; when that is unknown, it is imported without them.
        var sourceKnown = McpConfigScanner.SettingsSourceKnown(server);
        var copy = new CheckBox { Content = $"Copy its settings ({string.Join(", ", server.EnvNames.Concat(server.HeaderNames))}) into {Workspace.Core.Platform.SecureStore.Mechanism}", IsChecked = sourceKnown, IsVisible = server.HasSettings && sourceKnown };
        // A hosted server's settings are sent only as the headers they are named as: show which value goes where (masked) before importing.
        var settings = server.HasSettings && sourceKnown ? McpConfigScanner.ReadSettings(server) : new Dictionary<string, string>();
        var mapping = server.Transport == "http" && settings.Count > 0 ? RemoteMcpCredentials.Map(settings, server.HeaderNames) : null;
        var body = Kit.Column(10,
            Kit.Text($"T-Rex will add \"{server.Name}\" from {server.Source} to your connected tools. T-Rex asks before each use. {server.Source} keeps its own copy; nothing is changed there.", "body"),
            Kit.Text((server.Transport == "http" ? "Address: " : "Runs: ") + Trex.Core.Runtime.Redactor.RedactPaths(server.Summary), "small"),
            copy,
            mapping is null ? null : Kit.Text("Sent with each request when copied:\n" + string.Join("\n", mapping.Describe()), "small"),
            server.HasSettings && !sourceKnown ? Kit.Text(UnknownSettingsSource, "small") : null);
        foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;
        if (await Window.Dialogs.ShowAsync($"Import {server.Name}?", body, ["Import", "Cancel"]) != 0) return;
        try
        {
            var values = copy.IsChecked == true ? settings : new Dictionary<string, string>();
            var description = $"Imported from {server.Source} ({Trex.Core.Runtime.Redactor.RedactPaths(server.ConfigPath)}).";
            if (server.Transport == "http")
            {
                // Only settings named as headers are sent, each under its own name; nothing is promoted to a bearer token.
                var credentials = RemoteMcpCredentials.Map(values, server.HeaderNames);
                Workspace.Core.Skills.AddRemoteMcpServer(server.Name, server.Url, credentials.BearerToken, description, credentials.Headers);
            }
            else
            {
                Workspace.Core.Skills.AddMcpServer(server.Name, server.Command, server.Args, values.Where(pair => server.EnvNames.Contains(pair.Key)).ToDictionary(), description: description);
            }
            Workspace.Settings.AcknowledgedMcp.Add(McpConsent.Entry(server.Key, McpConsent.Definition(server)));
            Workspace.SaveSettings();
            Window.Toast($"{server.Name} imported", "Find it under Connected tools. Agents get it with each request.", ToastKind.Success);
        }
        catch (Trex.Core.Skills.SkillException ex) { await Window.Dialogs.MessageAsync("Not imported", "Nothing was imported from this tool, and nothing on your computer changed.\n\n" + ex.Message); }
        Workspace.NotifyConnectionsChanged();
    }
}
