using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>A catalog file on disk cannot be verified, so it never replaces the catalog built into T-Rex.</summary>
public sealed class SkillCatalogCacheTests
{
    [Fact]
    public void A_hand_written_catalog_with_a_future_date_is_ignored()
    {
        using var sandbox = new Sandbox("catalog-cache");
        var builtIn = new SkillManager(sandbox.Platform).Catalog();
        Directory.CreateDirectory(sandbox.Platform.Paths.CacheRoot);
        File.WriteAllText(Path.Combine(sandbox.Platform.Paths.CacheRoot, "skills-catalog.json"),
            """{"format":"trex-skill-catalog","updated":"9999-12-31","source":"hand-written placeholder","skills":[],"packs":[]}""");

        var catalog = new SkillManager(sandbox.Platform).Catalog();

        Assert.Equal(builtIn.Updated, catalog.Updated);
        Assert.Equal(builtIn.Source, catalog.Source);
        Assert.Equal(builtIn.Skills.Select(skill => skill.Id), catalog.Skills.Select(skill => skill.Id));
    }
}
