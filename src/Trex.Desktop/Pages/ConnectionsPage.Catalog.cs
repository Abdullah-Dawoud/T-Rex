using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// The MCP catalog: browse open-source servers by the program a person actually uses, each row stating whether it is free or paid and what
/// the paid part is. Each card is one action from a working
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
        var count = Kit.Text("", "caption");
        var body = Kit.Column(16);
        void Render()
        {
            _catalogQuery = search.Text ?? "";
            body.Children.Clear();
            // Both catalogs: this file's entries and the ones the skill catalog already carries. What each one costs is on its row, not in a filter.
            var programs = McpCatalog.ProgramsWith(McpCatalog.Available(Workspace.Core.Skills.Catalog().Skills));
            var shown = 0;
            foreach (var group in McpCatalog.Groups)
            {
                var inGroup = programs.Where(program => program.Group.Equals(group.Id, StringComparison.Ordinal)).Select(program => (Program: program, Rows: Rows(program)))
                    .Where(item => item.Rows.Count > 0 && Matches(item.Program, item.Rows, _catalogQuery)).ToList();
                if (inGroup.Count == 0) continue;
                shown += inGroup.Count;
                var grid = new ResponsiveGrid { MinCellWidth = 340, Gap = 12, Masonry = true };
                foreach (var (program, rows) in inGroup) grid.Children.Add(ProgramCard(program, rows));
                body.Children.Add(Kit.Column(10, Kit.SectionHeader(group.Name, group.Summary), grid));
            }
            if (shown == 0)
                body.Children.Add(Kit.Card(Kit.Column(6,
                    Kit.Text("Nothing matches that program", "subtitle"),
                    Kit.Text("Try the name of the program you have open, or the kind of work: Revit, Gmail, Postgres, PDF, diagrams.", "small")), 14));
            // Programs, not servers: the bridge is one server under both Revit and AutoCAD, and a count nobody can reproduce by looking is worse than no count.
            count.Text = $"{shown} programs · free or paid, said on each row";
        }
        search.TextChanged += (_, _) => Render();
        Render();
        var header = Kit.Column(6, count, search);
        return Kit.Column(14, header, body);
    }

    /// <summary>The servers a program shows: the catalog entries plus anything T-Rex ships itself for it.</summary>
    private List<(string Id, string Name, string Description, string Setup, bool Builtin, McpCatalogEntry? Entry)> Rows(McpCatalogProgram program)
    {
        var catalog = Workspace.Core.Skills.Catalog().Skills.ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        var rows = new List<(string, string, string, string, bool, McpCatalogEntry?)>();
        foreach (var id in program.Servers.Distinct(StringComparer.Ordinal))
        {
            if (id == McpCatalog.BridgeServerId)
            {
                rows.Add((id, "Autodesk AI Bridge", "T-Rex's own bridge into Revit and AutoCAD: agents read and edit models after you confirm each change.", "", true, null));
                continue;
            }
            var entry = McpCatalog.Entry(id);
            catalog.TryGetValue(id, out var existing);
            // A server both catalogs carry is shown once, described by whichever was checked or reviewed later.
            if (entry is not null && existing is not null && string.CompareOrdinal(existing.LastUpdated, entry.Verify.Checked) > 0)
            {
                rows.Add((id, existing.Name, existing.Description, "", false, null));
                continue;
            }
            if (entry is not null) rows.Add((id, entry.Manifest.Name, entry.Manifest.Description, entry.Setup, false, entry));
            else if (existing is not null) rows.Add((id, existing.Name, existing.Description, "", false, null));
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
        foreach (var row in rows) servers.Children.Add(ServerRow(row.Id, row.Name, row.Description, row.Setup, row.Builtin, row.Entry, installed.Contains(row.Id)));
        var title = Kit.Text(program.Name, "subtitle");
        var count = Kit.Badge(rows.Count == 1 ? "1 server" : $"{rows.Count} servers", Tone.Neutral);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        head.Children.Add(title);
        Grid.SetColumn(count, 1);
        head.Children.Add(count);
        var card = Kit.Card(Kit.Column(8, head, program.Note.Length > 0 ? Kit.Text(program.Note, "caption") : null, servers), 14);
        // A card is as tall as what it holds; the row still lines the columns up.
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }

    private Control ServerRow(string id, string name, string description, string setup, bool builtin, McpCatalogEntry? entry, bool installed)
    {
        var status = Kit.Badge(installed ? "Installed" : "Not installed", installed ? Tone.Success : Tone.Neutral);
        // Every row has the same shape: the server's name, what it does, the free/licence line, the setup line, then the action.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        head.Children.Add(Kit.Text(name, "body"));
        Grid.SetColumn(status, 1);
        head.Children.Add(status);
        var text = Kit.Text(description, "small");
        text.TextWrapping = TextWrapping.Wrap;
        var manifest = entry?.Manifest ?? Workspace.Core.Skills.ManifestOf(id);
        var facts = builtin
            ? "Built into T-Rex"
            : manifest is null ? "" : Facts(manifest, entry);
        var meta = Kit.Text(facts, "caption");
        var fit = manifest is null || installed ? null : Trex.Core.Integrations.ToolFits.For(manifest, Computer);
        var size = fit is null ? null : Kit.Text(fit.Short, "caption", FitBrush(fit));
        if (size is not null) { size.TextWrapping = TextWrapping.Wrap; ToolTip.SetTip(size, fit!.Line); }
        var costNote = manifest is { CostNote.Length: > 0 } ? Kit.Text(manifest.CostNote, "caption") : null;
        if (costNote is not null) costNote.TextWrapping = TextWrapping.Wrap;
        meta.TextWrapping = TextWrapping.Wrap;
        if (entry is not null) ToolTip.SetTip(meta, $"Source: {entry.Verify.Repository} at {(entry.Verify.Commit.Length > 7 ? entry.Verify.Commit[..7] : entry.Verify.Commit)}, checked {entry.Verify.Checked}.");
        var actions = Kit.Wrap(
            installed
                ? Kit.Button("Manage", () => _ = Window.Page<SkillsPage>("skills").ShowByIdAsync(id), "subtle", Icons.Settings)
                : builtin
                    ? Kit.Button("Connect", () => _ = ConnectBridgeAsync(), "primary", Icons.Plug)
                    : entry is not null
                        ? Kit.Button("Add and connect", () => _ = AddAndConnectAsync(entry), "primary", Icons.Plus,
                            "Installs the pinned package, stores any key you enter, and tests the connection")
                        : Kit.Button("Add and connect", () => _ = AddSkillAsync(id), "primary", Icons.Plus,
                            "Installs it from the skill catalog, then connects and tests it"));
        var setupText = setup.Length > 0 ? Kit.Text(setup, "caption") : null;
        if (setupText is not null) setupText.TextWrapping = TextWrapping.Wrap;
        return Kit.Panel(new Border
        {
            Padding = new Thickness(10, 8),
            Child = Kit.Column(6, head, text, meta, size, costNote, setupText, actions),
        });
    }

    private static string KindLabel(McpCatalogEntry entry) => entry.Verify.Package?.Kind switch { "npm" => "npm", "pypi" => "PyPI", _ => "hosted" };

    /// <summary>Whether it is free or paid, then the licence and version that were checked, then how it starts: one line, in that order.</summary>
    private static string Facts(SkillManifest manifest, McpCatalogEntry? entry)
    {
        var parts = new List<string> { CostWord(manifest) };
        if (ShortField().IsMatch(manifest.License)) parts.Add(manifest.License);
        if (entry is not null && entry.Verify.Package is null) parts.Add("hosted endpoint");
        else if (VersionField().IsMatch(manifest.Version)) parts.Add("v" + manifest.Version);
        if (entry is not null && entry.Verify.Package is not null) parts.Add(KindLabel(entry));
        return string.Join(" · ", parts);
    }

    /// <summary>The cost in the catalog's own words, so a row never reads "free" for a server that needs a plan.</summary>
    private static string CostWord(SkillManifest manifest) => SkillCosts.Of(manifest) switch
    {
        SkillCost.Paid => "Paid",
        SkillCost.FreeTier => "Free plan, paid beyond it",
        SkillCost.Local => "Free, runs on this computer",
        _ => "Free",
    };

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

    /// <summary>
    /// The same one action for a server the skill catalog already carries: install it with its permissions, then connect and test it. The
    /// install dialog is T-Rex's normal permission step, not a second decision.
    /// </summary>
    private async Task AddSkillAsync(string id)
    {
        var skills = Window.Page<SkillsPage>("skills");
        try
        {
            await skills.InstallByIdAsync(id);
            if (Workspace.Core.Skills.Installed().Any(skill => skill.Id == id)) await skills.ConnectByIdAsync(id);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException or SkillException)
        { Window.Toast(id, Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); }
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
