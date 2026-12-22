using Trex.Core.Integrations;
using Trex.Core.Skills;

namespace Trex.Core.Connections;

/// <summary>What a Tools row is. The type decides how it installs and is managed, never how it is listed.</summary>
public enum ToolType { Skill, McpServer, Connector, GitHubProject, Program, Extension }

public enum ToolStatus { Available, Ready, Disabled, NeedsSetup, Attention, Installing }

/// <summary>
/// One line in the Tools hub. It is a read-only summary over the owner of the capability (skill manager, MCP
/// registry, GitHub library, production tool registry, extensions). Nothing here installs or probes anything.
/// </summary>
public sealed record ToolRow(string Id, string Name, string Summary, ToolType Type, string Origin, ToolStatus Status, string StatusText,
    bool Installed, bool Enabled, IReadOnlyList<string> Teams, IReadOnlyList<string> Agents, string SourceUrl, string Provenance)
{
    public CapabilityEntry? Capability { get; init; }
    public IntegrationView? Library { get; init; }
    public ProductionTool? Program { get; init; }
    public string? ExtensionId { get; init; }
    /// <summary>Folder found in the skills directory that is not registered yet.</summary>
    public string? UnregisteredFolder { get; init; }
    /// <summary>Set when the same project or skill is listed by another owner, so it is not installed twice by mistake.</summary>
    public string DuplicateOf { get; init; } = "";
    /// <summary>One short line of facts for a card: stars, license, version or source.</summary>
    public string Meta { get; init; } = "";
    /// <summary>A failed install, check or connection, or something that needs repair. The card colour comes from this, not from <see cref="StatusText"/>.</summary>
    public bool Failed { get; init; }
    public string TypeLabel => Type switch
    {
        ToolType.Skill => "Skill", ToolType.McpServer => "Connected tool", ToolType.Connector => "Connector",
        ToolType.GitHubProject => "GitHub project", ToolType.Program => "Program", _ => "Extension",
    };
    /// <summary>
    /// Something needing a decision from the person. A tool that is not installed is a suggestion, not a problem, and belongs
    /// in Discover: one counter with two meanings made "2 need attention" mean one problem and one advertisement.
    /// </summary>
    public bool NeedsAttention => Installed && Status is ToolStatus.Attention or ToolStatus.NeedsSetup;
}

public static class ToolsCatalog
{
    public const string ScannerId = "cisco-skill-scanner";
    public const string GraphifyId = "graphify";

    public static IReadOnlyList<ToolRow> Build(TrexCore core, IReadOnlyList<CapabilityEntry> capabilities, string? teamId)
    {
        var rows = new List<ToolRow>();
        var registered = core.Skills.Installed();
        foreach (var entry in capabilities)
        {
            var type = entry.Kind switch
            {
                CapabilityKind.Skill => ToolType.Skill,
                CapabilityKind.Connector => ToolType.Connector,
                CapabilityKind.Program => ToolType.Program,
                _ => ToolType.McpServer,
            };
            // Programs and connectors are not switched on and off like skills; installed means usable.
            var switchable = type is ToolType.Skill or ToolType.McpServer;
            var status = !entry.Installed ? ToolStatus.Available
                : entry.NextAction is CapabilityNextAction.Repair or CapabilityNextAction.Permissions or CapabilityNextAction.Profile or CapabilityNextAction.Providers || entry.NeedsAttention ? ToolStatus.Attention
                : switchable && !entry.Enabled ? ToolStatus.Disabled
                : entry.NextAction is CapabilityNextAction.Account or CapabilityNextAction.Check ? ToolStatus.NeedsSetup
                : ToolStatus.Ready;
            rows.Add(new(entry.Id, entry.Name, entry.Purpose, type, OriginOf(entry), status, entry.Status, entry.Installed, entry.Enabled || !switchable && entry.Installed,
                entry.Teams, entry.Providers.Select(AgentName).Where(name => name.Length > 0).Distinct().ToArray(), SourceUrlOf(entry), ProvenanceOf(entry, registered))
            { Capability = entry, Meta = MetaOf(entry), Failed = entry.Failed });
        }
        foreach (var view in core.Integrations.Views(teamId))
        {
            var entry = view.Entry;
            var url = entry.RepositoryUrl;
            var twin = rows.FirstOrDefault(row => row.Type is ToolType.Skill or ToolType.McpServer
                && (row.SourceUrl.Contains(entry.Repository, StringComparison.OrdinalIgnoreCase) || row.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)));
            var installed = view.Status == IntegrationStatus.Installed;
            var status = installed ? ToolStatus.Ready : view.Status == IntegrationStatus.Installing ? ToolStatus.Installing
                : view.Status is IntegrationStatus.Unavailable or IntegrationStatus.Failed ? ToolStatus.Attention : ToolStatus.Available;
            rows.Add(new("library:" + entry.Id, entry.Name, entry.Description, ToolType.GitHubProject, "GitHub library", status,
                view.Status switch { IntegrationStatus.Installed => "Installed", IntegrationStatus.Installing => "Installing…", IntegrationStatus.Unavailable => "Needs setup first", IntegrationStatus.Failed => "Install failed", _ => "Available" },
                installed, installed, view.RecommendedReason is null ? [] : ["Recommended for your team"], [], url,
                $"{url} · {entry.License} · checked {entry.CheckedOn}")
            { Library = view, Failed = view.Status == IntegrationStatus.Failed, DuplicateOf = twin?.Name ?? "", Meta = $"{(entry.Stars.Length > 0 ? entry.Stars + " stars · " : "")}{entry.License}" });
        }
        foreach (var tool in ProductionTools.Catalog)
        {
            // The same program may already be listed as a built-in integration: one row, with the install controls attached.
            var existing = rows.FindIndex(row => row.Type == ToolType.Program && row.Name.Equals(tool.Name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) { rows[existing] = rows[existing] with { Program = tool }; continue; }
            var state = core.ProductionTools.Inspect(tool);
            var installed = state.Executable is not null;
            rows.Add(new("program:" + tool.Id, tool.Name, tool.Purpose, ToolType.Program, "Programs on this computer",
                installed ? ToolStatus.Ready : state.PartialManagedInstallation ? ToolStatus.Attention : ToolStatus.Available,
                installed ? "Found · " + (state.Source ?? "this computer") : state.PartialManagedInstallation ? "Incomplete installation" : "Not installed",
                installed, installed, [], [], tool.Source, $"{tool.Source} · {tool.License}") { Program = tool, Meta = tool.License });
        }
        var graphify = core.Graphify.Installed;
        rows.Add(new("extension:" + GraphifyId, "Graphify", "Local code index for project memory and agent MCP queries.", ToolType.Extension, "Extensions",
            graphify is null ? core.Graphify.HasInstallRecord ? ToolStatus.Attention : ToolStatus.Available
                : graphify.Version == GraphifyExtension.Version ? ToolStatus.Ready : ToolStatus.NeedsSetup,
            graphify is null ? core.Graphify.HasInstallRecord ? "Files missing" : "Not installed"
                : graphify.Version == GraphifyExtension.Version ? "Installed · " + graphify.Version : "Update available · " + graphify.Version,
            graphify is not null, graphify is not null, [], [], "https://pypi.org/project/graphifyy/", "Graphify Labs · PyPI · needs uv and Python")
        { ExtensionId = GraphifyId });
        var scanner = core.SkillScanner.Installed;
        var scannerCurrent = scanner is not null && scanner.Version == CiscoSkillScanner.Version;
        var scannerFailure = scannerCurrent ? "" : core.Settings.ToolInstallFailures.GetValueOrDefault(CiscoSkillScanner.Id) ?? "";
        rows.Add(new("extension:" + ScannerId, "Cisco Skill Scanner", "Static analysis of skill files before installation. It never runs skill code.", ToolType.Extension, "Extensions",
            scannerCurrent ? ToolStatus.Ready : scannerFailure.Length > 0 ? ToolStatus.Attention : scanner is null ? ToolStatus.Available : ToolStatus.NeedsSetup,
            scannerCurrent ? "Installed · " + scanner.Version : scannerFailure.Length > 0 ? "Install failed · " + scannerFailure
                : scanner is null ? "Not installed" : "Update available · " + scanner.Version,
            scanner is not null, scanner is not null, [], [],
            "https://github.com/cisco-ai-defense/skill-scanner", "Cisco AI Defense · managed by T-Rex")
        { ExtensionId = ScannerId, Failed = scannerFailure.Length > 0 });

        // Skills dropped into the skills folder by hand are found here and offered for registration.
        foreach (var found in core.Skills.DiscoverUnregistered())
            rows.Add(new("custom:" + found.Folder, found.Name, found.Description, ToolType.Skill, "Custom · found in skills folder",
                found.Problem.Length > 0 ? ToolStatus.Attention : ToolStatus.NeedsSetup,
                found.Problem.Length > 0 ? "Cannot register · " + found.Problem : "Found, not registered yet", false, false, [], [], "", found.Folder)
            { UnregisteredFolder = found.Folder });

        MarkConflicts(rows);
        return rows;
    }

    private static void MarkConflicts(List<ToolRow> rows)
    {
        var skills = rows.Where(row => row.Type == ToolType.Skill && row.Installed).ToList();
        foreach (var group in skills.GroupBy(row => row.Name.Trim().ToLowerInvariant()).Where(group => group.Count() > 1))
            foreach (var row in group)
            {
                var index = rows.IndexOf(row);
                rows[index] = row with { DuplicateOf = group.First(other => other != row).Origin };
            }
    }

    private static string MetaOf(CapabilityEntry entry)
    {
        if (entry.Manifest is not { } manifest) return entry.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "" : entry.Source;
        return string.Join(" · ", new[] { "v" + manifest.Version, manifest.License, manifest.Author }.Where(part => !string.IsNullOrWhiteSpace(part) && part != "v"));
    }

    private static string OriginOf(CapabilityEntry entry)
    {
        if (entry.Manifest is null) return "Built in";
        return entry.Manifest.Trust switch
        {
            SkillTrust.Local => "Custom · added by you",
            SkillTrust.Community => "Community catalog",
            _ => entry.Manifest.Homepage.Contains("github.com", StringComparison.OrdinalIgnoreCase) ? "GitHub · reviewed" : "Reviewed catalog",
        };
    }

    private static string SourceUrlOf(CapabilityEntry entry) =>
        entry.Manifest?.Homepage.Length > 0 ? entry.Manifest.Homepage : entry.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? entry.Source : "";

    private static string ProvenanceOf(CapabilityEntry entry, IReadOnlyList<InstalledSkill> registered)
    {
        var parts = new List<string>();
        if (entry.Manifest is { } manifest)
        {
            if (manifest.Author.Length > 0) parts.Add(manifest.Author);
            parts.Add("version " + manifest.Version);
            if (manifest.License.Length > 0) parts.Add(manifest.License);
            if (registered.FirstOrDefault(skill => skill.Id == entry.Id) is { } skill) parts.Add("installed " + skill.InstalledAt.LocalDateTime.ToString("d MMM yyyy"));
        }
        else parts.Add(entry.Source);
        return string.Join(" · ", parts);
    }

    private static string AgentName(string providerRow)
    {
        var colon = providerRow.IndexOf(':');
        return colon > 0 && providerRow.Contains("Compatible", StringComparison.OrdinalIgnoreCase) ? providerRow[..colon] : "";
    }

    // ------------------------------------------------------------------ filtering

    // Skills have their own page in the sidebar and one number that belongs to them, so Tools does not carry a second door to
    // the same catalogue with a different count on it.
    public static readonly string[] Tabs = ["Installed", "Discover", "Catalog", "Connected tools", "Needs attention"];

    public static bool InTab(ToolRow row, string tab) => tab switch
    {
        "Installed" => row.Installed || row.UnregisteredFolder is not null,
        "Discover" => !row.Installed && row.UnregisteredFolder is null,
        "Connected tools" => row.Type is ToolType.McpServer or ToolType.Connector && row.Installed,
        "Needs attention" => row.NeedsAttention,
        // The catalog is its own view over the MCP catalog (ConnectionsPage.Catalog.cs), not a filter over these rows.
        "Catalog" => false,
        _ => true,
    };

    /// <summary>Tab, free text (every word must match), type and team filters. Empty team means any team.</summary>
    public static IReadOnlyList<ToolRow> Filter(IEnumerable<ToolRow> rows, string tab, string query, string type, string team, string source)
    {
        var words = (query ?? "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return rows.Where(row => InTab(row, tab)
                && (type is "" or "All types" || row.TypeLabel.Equals(type, StringComparison.OrdinalIgnoreCase))
                && (source is "" or "All sources" || row.Origin.Equals(source, StringComparison.OrdinalIgnoreCase))
                && (team is "" or "Any team" || row.Teams.Any(item => item.Contains(team, StringComparison.OrdinalIgnoreCase))
                    || row.Capability?.Attached == true && team == "Current team")
                && words.All(word => Text(row).Contains(word, StringComparison.OrdinalIgnoreCase)))
            // The skill scanner and Graphify are the two built-in utilities: they always lead the list, ahead of every other program.
            .OrderBy(row => row.ExtensionId is ScannerId or GraphifyId ? 0 : 1)
            .ThenBy(row => row.Status == ToolStatus.Installing ? 0 : row.Status == ToolStatus.Attention ? 1 : row.Installed ? 2 : 3)
            // While searching, a match in the name comes before a match in the description. Otherwise what suits the team in use comes first.
            .ThenBy(row => words.Count(word => !row.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(row => row.Library?.RecommendedReason is null ? 1 : 0)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Everything a search looks in: what the card shows, and what the project says it is for and works with.</summary>
    private static string Text(ToolRow row) => string.Join(' ', new[] { row.Name, row.Summary, row.TypeLabel, row.Origin, row.StatusText, string.Join(' ', row.Teams) }
        .Concat(row.Library?.Entry is { } entry
            ? [entry.Category, entry.Repository, entry.Interfaces, entry.Executable, string.Join(' ', entry.TeamReasons.Values), string.Join(' ', entry.Dependencies)] : Array.Empty<string>()));

    public static (int Installed, int Available, int Attention, int Enabled) Counts(IEnumerable<ToolRow> rows)
    {
        var list = rows.ToList();
        return (list.Count(row => row.Installed), list.Count(row => !row.Installed && row.UnregisteredFolder is null),
            list.Count(row => row.NeedsAttention), list.Count(row => row.Installed && row.Enabled));
    }
}
