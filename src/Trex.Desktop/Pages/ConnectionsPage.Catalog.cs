using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// The MCP catalog: browse free, open-source servers by the program a person actually uses. Each card is one action from a working
/// connection, because adding a server runs the same install, key, connect and test path the rest of Tools uses.
/// </summary>
public sealed partial class ConnectionsPage
{
    internal const string CatalogTab = "Catalog";

    private string _catalogQuery = "";

    private Control BuildCatalogPanel()
    {
        var search = new TextBox { Text = _catalogQuery, PlaceholderText = "Search a program: Revit, Blender, Gmail, Postgres, PDF…" };
        AutomationProperties.SetName(search, "Search the MCP catalog");
        var body = Kit.Column(16);
        void Render()
        {
            _catalogQuery = search.Text ?? "";
            body.Children.Clear();
            var installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
            var programs = McpCatalog.ProgramsWith(installed);
            var shown = 0;
            foreach (var group in McpCatalog.Groups)
            {
                var inGroup = programs.Where(program => program.Group.Equals(group.Id, StringComparison.Ordinal)).Select(program => (Program: program, Rows: Rows(program)))
                    .Where(item => item.Rows.Count > 0 && Matches(item.Program, item.Rows, _catalogQuery)).ToList();
                if (inGroup.Count == 0) continue;
                shown += inGroup.Count;
                var grid = new ResponsiveGrid { MinCellWidth = 340, Gap = 12 };
                foreach (var (program, rows) in inGroup) grid.Children.Add(ProgramCard(program, rows));
                body.Children.Add(Kit.Column(10, Kit.SectionHeader(group.Name, group.Summary), grid));
            }
            if (shown == 0)
                body.Children.Add(Kit.Card(Kit.Column(6,
                    Kit.Text("Nothing matches that program", "subtitle"),
                    Kit.Text("Try the name of the program you have open, or the kind of work: Revit, Gmail, Postgres, PDF, diagrams.", "small")), 14));
        }
        search.TextChanged += (_, _) => Render();
        Render();
        var header = Kit.Column(6,
            Kit.Text($"{McpCatalog.Servers.Count} servers · {McpCatalog.Programs.Count} programs · free and open source", "caption"),
            search);
        return Kit.Column(14, header, body);
    }

    /// <summary>The servers a program shows: the catalog entries plus anything T-Rex ships itself for it.</summary>
    private List<(string Id, string Name, string Description, string Setup, bool Builtin, McpCatalogEntry? Entry)> Rows(McpCatalogProgram program)
    {
        var catalog = Workspace.Core.Skills.Catalog().Skills.ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        var rows = new List<(string, string, string, string, bool, McpCatalogEntry?)>();
        foreach (var id in program.Servers)
        {
            if (id == McpCatalog.BridgeServerId)
            {
                rows.Add((id, "Autodesk AI Bridge", "T-Rex's own bridge into Revit and AutoCAD: agents read and edit models after you confirm each change.", "", true, null));
                continue;
            }
            if (McpCatalog.Entry(id) is { } entry)
                rows.Add((id, entry.Manifest.Name, entry.Manifest.Description, entry.Setup, false, entry));
            else if (catalog.TryGetValue(id, out var manifest))
                rows.Add((id, manifest.Name, manifest.Description, "", false, null));
        }
        return rows;
    }

    private static bool Matches(McpCatalogProgram program, List<(string Id, string Name, string Description, string Setup, bool Builtin, McpCatalogEntry? Entry)> rows, string query)
    {
        var words = (query ?? "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return true;
        var haystack = program.Name + " " + string.Join(' ', program.Keywords) + " " + string.Join(' ', rows.Select(row => row.Name + " " + row.Description));
        return words.All(word => haystack.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private Control ProgramCard(McpCatalogProgram program, List<(string Id, string Name, string Description, string Setup, bool Builtin, McpCatalogEntry? Entry)> rows)
    {
        var installed = Workspace.Core.Skills.Installed().Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        var servers = Kit.Column(8);
        foreach (var row in rows) servers.Children.Add(ServerRow(program.Name, row.Id, row.Name, row.Description, row.Setup, row.Builtin, row.Entry, installed.Contains(row.Id)));
        var title = Kit.Text(program.Name, "subtitle");
        var count = Kit.Badge(rows.Count == 1 ? "1 server" : $"{rows.Count} servers", Tone.Neutral);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        head.Children.Add(title);
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        return Kit.Card(Kit.Column(8, head, program.Note.Length > 0 ? Kit.Text(program.Note, "caption") : null, servers), 14);
    }

    private Control ServerRow(string programName, string id, string name, string description, string setup, bool builtin, McpCatalogEntry? entry, bool installed)
    {
        var status = Kit.Badge(installed ? "Installed" : "Not installed", installed ? Tone.Success : Tone.Neutral);
        // The card is already titled with the program: a server called the same thing does not say its name twice.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        if (!name.Equals(programName, StringComparison.OrdinalIgnoreCase)) head.Children.Add(Kit.Text(name, "body"));
        Grid.SetColumn(status, 1);
        head.Children.Add(status);
        var text = Kit.Text(description, "small");
        text.TextWrapping = TextWrapping.Wrap;
        var facts = entry is null
            ? (builtin ? "Built into T-Rex" : MetaOf(id))
            : $"Free · {entry.Manifest.License} · v{entry.Manifest.Version} · {KindLabel(entry)}";
        var meta = Kit.Text(facts, "caption");
        meta.TextWrapping = TextWrapping.Wrap;
        if (entry is not null) ToolTip.SetTip(meta, $"Source: {entry.Verify.Repository} at {(entry.Verify.Commit.Length > 7 ? entry.Verify.Commit[..7] : entry.Verify.Commit)}, checked {entry.Verify.Checked}.");
        var actions = Kit.Wrap(
            installed
                ? Kit.Button("Manage", () => _ = Window.Page<SkillsPage>("skills").ShowByIdAsync(id), "subtle", Icons.Settings)
                : builtin
                    ? Kit.Button("Connect", () => _ = ConnectBridgeAsync(), "primary", Icons.Plug)
                    : Kit.Button("Add and connect", () => _ = AddAndConnectAsync(entry!), "primary", Icons.Plus,
                        "Installs the pinned package, stores any key you enter, and tests the connection"));
        var setupText = setup.Length > 0 ? Kit.Text(setup, "caption") : null;
        if (setupText is not null) setupText.TextWrapping = TextWrapping.Wrap;
        return Kit.Panel(new Border
        {
            Padding = new Thickness(10, 8),
            Child = Kit.Column(6, head, text, meta, setupText, actions),
        });
    }

    private static string KindLabel(McpCatalogEntry entry) => entry.Verify.Package?.Kind switch { "npm" => "npm", "pypi" => "PyPI", _ => "hosted" };

    /// <summary>One factual line for a server the skill catalog already carries: free, then its licence and version when they read as such.</summary>
    private string MetaOf(string id)
    {
        var manifest = Workspace.Core.Skills.Catalog().Skills.FirstOrDefault(skill => skill.Id == id);
        if (manifest is null) return "";
        var parts = new List<string> { "Free" };
        if (ShortField().IsMatch(manifest.License)) parts.Add(manifest.License);
        if (VersionField().IsMatch(manifest.Version)) parts.Add("v" + manifest.Version);
        return string.Join(" · ", parts);
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.+-]{1,20}$")]
    private static partial System.Text.RegularExpressions.Regex ShortField();

    [System.Text.RegularExpressions.GeneratedRegex(@"^v?[0-9][A-Za-z0-9.+-]*$")]
    private static partial System.Text.RegularExpressions.Regex VersionField();

    private async Task ConnectBridgeAsync()
    {
        try { await new ConnectWizard(Window).BridgeAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        { Window.Toast("Autodesk AI Bridge", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
        RefreshHub();
    }

    /// <summary>
    /// Add and connect in one action: the same wizard the rest of Tools uses. A server that cannot start without a path gets the project
    /// the person has open, or asks for one file.
    /// </summary>
    private async Task AddAndConnectAsync(McpCatalogEntry entry)
    {
        var manifest = entry.Manifest;
        if (entry.PathArgument.Length > 0)
        {
            var path = await PathForAsync(entry);
            if (path is null) return;
            manifest = McpCatalog.WithPath(manifest, path);
        }
        try
        {
            var connected = await new ConnectWizard(Window).RunManifestAsync(manifest);
            Window.Toast(entry.Manifest.Name, connected ? "Connected and tested." : "Added. Open its card to finish.", connected ? ToastKind.Success : ToastKind.Info);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        { Window.Toast(entry.Manifest.Name, Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
        RefreshHub();
    }

    private async Task<string?> PathForAsync(McpCatalogEntry entry)
    {
        if (entry.PathArgument == "folder")
        {
            if (Workspace.Project is null) await Window.PickProjectAsync();
            return Workspace.Project?.Path;
        }
        var box = new TextBox { PlaceholderText = "Path to the file, for example C:\\work\\data.sqlite", MinWidth = 420 };
        AutomationProperties.SetName(box, "File path");
        var body = Kit.Column(8, Kit.Text(entry.Setup.Length > 0 ? entry.Setup : "Choose the file this server works on.", "body"), box);
        if (await Window.Dialogs.ShowAsync(entry.Manifest.Name, body, ["Use this file", "Cancel"]) != 0) return null;
        var text = (box.Text ?? "").Trim();
        return text.Length > 0 ? text : null;
    }
}
