using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Integrations;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>The unified Tools registry and the removal of media generation.</summary>
public class ToolsCatalogTests
{
    private static IReadOnlyList<ToolRow> Rows(TrexCore core) =>
        ToolsCatalog.Build(core, CapabilityHub.Build(core, [], [], null, false, useProfileTeam: false), null);

    [Fact]
    public void Every_kind_of_capability_is_listed_once_with_its_type_and_origin()
    {
        using var sandbox = new Sandbox("tools-catalog");
        var core = sandbox.Core();
        var server = core.Skills.AddMcpServer("Registry journey", "node", ["server.js"], new Dictionary<string, string>());
        var rows = Rows(core);

        // The 15 GitHub projects of the existing library are all there, none duplicated, still marked as the GitHub library.
        var library = rows.Where(row => row.Type == ToolType.GitHubProject).ToList();
        Assert.Equal(IntegrationCatalog.All.Count, library.Count);
        Assert.Equal(library.Count, library.Select(row => row.Id).Distinct().Count());
        Assert.All(library, row => Assert.Equal("GitHub library", row.Origin));
        Assert.All(library, row => Assert.StartsWith("https://github.com/", row.SourceUrl));

        Assert.Contains(rows, row => row.Id == server.Id && row.Type == ToolType.McpServer && row.Installed);
        Assert.Contains(rows, row => row.Type == ToolType.Skill);
        Assert.Contains(rows, row => row.Type == ToolType.Program && row.Program?.Id == "blender");
        Assert.Contains(rows, row => row.Type == ToolType.Extension && row.ExtensionId == ToolsCatalog.GraphifyId);
        Assert.Equal(rows.Count, rows.Select(row => row.Id).Distinct().Count());
    }

    [Fact]
    public void Tabs_search_type_and_team_filters_work_on_the_same_list()
    {
        using var sandbox = new Sandbox("tools-filter");
        var core = sandbox.Core();
        core.Skills.AddMcpServer("Filter journey", "node", ["server.js"], new Dictionary<string, string>());
        var rows = Rows(core);

        var installed = ToolsCatalog.Filter(rows, "Installed", "", "", "", "");
        var discover = ToolsCatalog.Filter(rows, "Discover", "", "", "", "");
        Assert.Contains(installed, row => row.Name == "Filter journey");
        Assert.DoesNotContain(discover, row => row.Name == "Filter journey");
        Assert.All(installed, row => Assert.True(row.Installed));
        Assert.All(discover, row => Assert.False(row.Installed));
        Assert.Equal(rows.Count(row => row.Installed), installed.Count);

        Assert.All(ToolsCatalog.Filter(rows, "Connected tools", "", "", "", ""), row => Assert.True(row.Type is ToolType.McpServer or ToolType.Connector));
        // The page lists every kind a person can install, not only skills: a row's type comes from the one closed set the
        // catalogue defines, and the type filter selects exactly the rows that carry that value and nothing else.
        Assert.All(rows, row => Assert.Contains(row.Type, Enum.GetValues<ToolType>()));
        var discoverRows = ToolsCatalog.Filter(rows, "Discover", "", "", "", "");
        foreach (var label in discoverRows.Select(row => row.TypeLabel).Distinct(StringComparer.Ordinal))
            Assert.Equal(
                discoverRows.Where(row => row.TypeLabel == label).Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal),
                ToolsCatalog.Filter(rows, "Discover", "", label, "", "").Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Single(ToolsCatalog.Filter(rows, "Installed", "filter journey", "", "", ""));
        Assert.Empty(ToolsCatalog.Filter(rows, "Discover", "no-such-capability-anywhere", "", "", ""));
        Assert.All(ToolsCatalog.Filter(rows, "Discover", "", "GitHub project", "", ""), row => Assert.Equal(ToolType.GitHubProject, row.Type));
        Assert.All(ToolsCatalog.Filter(rows, "Discover", "", "", "", "GitHub library"), row => Assert.Equal("GitHub library", row.Origin));
        // A team filter only keeps what that team lists as recommended; nothing is attached by it.
        Assert.All(ToolsCatalog.Filter(rows, "Discover", "", "", "Software", ""), row => Assert.Contains(row.Teams, team => team.Contains("Software", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void A_skill_folder_copied_in_by_hand_is_found_then_registered_without_any_hardcoded_entry()
    {
        using var sandbox = new Sandbox("tools-discovery");
        var core = sandbox.Core();
        Assert.DoesNotContain(Rows(core), row => row.UnregisteredFolder is not null);

        var folder = Path.Combine(core.Platform.Paths.Skills, "release-notes-checker");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: Release notes checker\ndescription: Checks release notes.\n---\nBody.\n");
        Directory.CreateDirectory(Path.Combine(core.Platform.Paths.Skills, "broken-skill"));
        File.WriteAllText(Path.Combine(core.Platform.Paths.Skills, "broken-skill", "SKILL.md"), "no front matter here");

        var found = Rows(core).Where(row => row.UnregisteredFolder is not null).ToList();
        var good = Assert.Single(found, row => row.Name == "Release notes checker");
        Assert.Equal(ToolStatus.NeedsSetup, good.Status);
        Assert.Equal("Custom · found in skills folder", good.Origin);
        Assert.Contains(found, row => row.Name == "broken-skill" && row.Status == ToolStatus.Attention);
        // Found is not installed: no agent can use it until it is registered.
        Assert.DoesNotContain(core.Skills.Installed(), skill => skill.Manifest.Name == "Release notes checker");

        core.Skills.AddFromFolder(folder);
        Assert.DoesNotContain(Rows(core), row => row.Name == "Release notes checker" && row.UnregisteredFolder is not null);
        Assert.Contains(Rows(core), row => row.Name == "Release notes checker" && row.Type == ToolType.Skill && row.Installed);
    }

    [Fact]
    public void Media_generation_is_gone_from_the_product()
    {
        var types = typeof(TrexCore).Assembly.GetTypes().Select(type => type.Name).ToArray();
        Assert.DoesNotContain(types, name => name.StartsWith("MediaEngine", StringComparison.Ordinal) || name.StartsWith("MediaProduction", StringComparison.Ordinal)
            || name.StartsWith("MediaCapability", StringComparison.Ordinal) || name is "MediaRequest" or "MediaOnlyExecution" or "EducationalProduction" or "ProductionPlanner");
        Assert.DoesNotContain(typeof(Trex.Core.Settings.TrexSettings).GetProperties(), property => property.Name == "MediaEngines");
        Assert.Empty(Trex.Core.Teams.JobTeamCatalog.All.Where(team => team.Id is "image-team" or "video-team" or "ai-image-generation" or "ai-video-production"));
        // Blender, CAD and 3D work is untouched.
        Assert.NotNull(ProductionTools.FindDefinition("blender"));
        Assert.Contains(Trex.Core.Teams.JobTeamCatalog.All, team => team.Id == "modeling-animation");
        Assert.Contains(Trex.Core.Teams.JobTeamCatalog.All, team => team.Id == "engineering-cad");
    }
}
