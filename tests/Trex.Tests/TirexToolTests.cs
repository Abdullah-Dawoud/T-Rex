using Trex.Core.Connections;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TirexToolTests
{
    [Fact]
    public void Quota_labels_distinguish_local_operations_and_external_services()
    {
        var catalog = SkillManager.BuiltInCatalog().Skills.Concat(Trex.Core.Skills.McpCatalog.Skills()).ToArray();
        Assert.Contains("no external API quota", ToolCatalogPresentation.For(catalog.Single(s => s.Id == "repomix")).Quota);
        Assert.Contains("limits apply", ToolCatalogPresentation.For(catalog.Single(s => s.Id == "github-mcp")).Quota);
        Assert.Contains("service limits", ToolCatalogPresentation.For(catalog.Single(s => s.Id == "context7")).Quota);
    }

    [Fact]
    public void Catalog_does_not_infer_free_usage_or_trust_from_GitHub()
    {
        var entry = new SkillManifest { Id = "unknown", Name = "Unknown", Homepage = "https://github.com/example/tool", Kind = SkillKind.Mcp, Mcp = new() };
        var shown = ToolCatalogPresentation.For(entry);
        Assert.Contains("Unknown", shown.Quota);
        Assert.False(shown.Featured);
        Assert.Contains("not a sandbox", shown.Trust);
    }

    [Fact]
    public void Discovery_does_not_pick_metered_search_or_mutating_calls_for_connection_test()
    {
        Assert.Null(ReadOnlyTools.Pick("unknown", ["search_web", "run_command", "browser_click", "delete_file"]));
        Assert.Equal("list_items", ReadOnlyTools.Pick("unknown", ["create_item", "list_items"])?.Tool);
    }

    [Fact]
    public void Package_executable_cannot_escape_its_private_package_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tirex-package-boundary");
        Assert.Throws<InvalidOperationException>(() => ManagedPackages.ResolvePackageBin(folder, "../outside.js"));
        Assert.Throws<InvalidOperationException>(() => ManagedPackages.ResolvePackageBin(folder, Path.Combine(Path.GetTempPath(), "outside.js")));
    }

    [Fact]
    public void Read_probe_requiring_arguments_remains_untested_instead_of_receiving_empty_arguments()
    {
        Assert.Null(ReadOnlyTools.Pick("unknown", ["get_item"], [new("get_item", "Read item", """{"type":"object","required":["id"]}""")]));
    }
}
