using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 176: cancelling mid-pack reported the whole pack as installed.</summary>
public sealed class PackSummaryTests
{
    [Fact]
    public void A_cancelled_pack_reports_what_was_installed_and_what_was_not()
    {
        var (title, message, complete) = SkillsPage.PackSummary("Writing", 1, [], ["Editor", "Reviewer"]);
        Assert.False(complete);
        Assert.Equal("Pack installation cancelled", title);
        Assert.Contains("1 skill from Writing installed.", message);
        Assert.Contains("Editor, Reviewer", message);
    }

    [Fact]
    public void A_complete_pack_counts_what_succeeded()
    {
        var (title, message, complete) = SkillsPage.PackSummary("Writing", 3, [], []);
        Assert.True(complete);
        Assert.Equal("Pack installed", title);
        Assert.StartsWith("3 skills", message);
    }

    [Fact]
    public void Failures_are_listed_with_the_count()
    {
        var (title, message, _) = SkillsPage.PackSummary("Writing", 2, ["Editor: download failed"], []);
        Assert.Equal("Some skills were not installed", title);
        Assert.Contains("2 skills from Writing installed.", message);
        Assert.Contains("Editor: download failed", message);
    }
}
