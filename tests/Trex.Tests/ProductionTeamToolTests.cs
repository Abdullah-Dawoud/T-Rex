using Trex.Core.Connections;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 82: a team template's tool id without a definition hit a null-forgiving operator in the catalog's static
/// initializer, so one renamed tool made every team fail to load. The missing tool is now dropped from that team and recorded.
/// </summary>
public sealed class ProductionTeamToolTests
{
    [Fact]
    public void A_removed_tool_definition_drops_that_requirement_and_is_recorded()
    {
        var known = ProductionTools.FindDefinition("blender")!;
        ProductionTool? WithoutGimp(string id) => id == "gimp" ? null : ProductionTools.FindDefinition(id);

        var requirements = ProductionTeams.ToolRequirements("placeholder-team", ["gimp", "blender"], WithoutGimp).ToList();

        var only = Assert.Single(requirements);
        Assert.Equal(known.Id, only.Id);
        Assert.Equal(RequirementLevel.Recommended, only.Level);
        Assert.Contains("placeholder-team: gimp", ProductionTeams.MissingTools);
    }

    [Fact]
    public void The_shipped_catalog_loads_and_every_template_tool_is_defined()
    {
        Assert.NotEmpty(JobTeamCatalog.All);
        Assert.DoesNotContain(ProductionTeams.MissingTools, entry => !entry.StartsWith("placeholder-team:", StringComparison.Ordinal));
    }
}
