using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>Item 173: the catalog was re-parsed and re-validated on every call.</summary>
public class SkillCatalogCacheTests
{
    [Fact]
    public void The_catalog_is_built_once_per_manager()
    {
        using var box = new Sandbox("catalog-cache");
        var manager = new SkillManager(box.Platform);
        var first = manager.Catalog();
        Assert.Same(first, manager.Catalog());
        Assert.NotEmpty(first.Skills);
    }
}
