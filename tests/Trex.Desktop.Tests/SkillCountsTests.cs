using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Skills;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester read five answers to one question across Tools, Skills, the composer's picker and the context window, and
/// none of the five said whether it counted what is installed or what is available. One formula, one set of words.
/// </summary>
public sealed class SkillCountsTests
{
    [Fact]
    public void The_line_names_both_numbers()
    {
        Assert.Equal("0 installed · 54 available", SkillCounts.Line(0, 54));
        Assert.Equal("3 installed · 1 available", SkillCounts.Line(3, 1));
    }

    [Fact]
    public void An_installed_skill_is_not_counted_again_as_available()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-skill-counts-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        var (installed, available) = SkillCounts.Of(core.Skills);
        var catalog = core.Skills.Catalog().Skills.Count;
        Assert.Equal(core.Skills.Installed().Count, installed);
        Assert.Equal(catalog - installed, available);
    }
}
