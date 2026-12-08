using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 234: a person who set the review rounds to zero was told "review off in Settings" with no way to reach the
/// setting. The link is a way in that also lets them change it, not a nag and not a redirect.
/// </summary>
public sealed class ReviewSettingLinkTests
{
    [Theory]
    [InlineData("Review Off", false)]
    [InlineData("Review Skipped", true)]
    [InlineData("Review Failed", false)]
    [InlineData("", false)]
    public void The_setting_is_offered_only_when_the_setting_is_why_there_was_no_review(string reviewStatus, bool shown) =>
        Assert.Equal(shown, HomePage.ShowsReviewSetting(reviewStatus));

    [Fact]
    public void The_link_opens_the_row_that_changes_it()
    {
        var page = Read("Pages", "HomePage.cs");
        Assert.Contains("Kit.Button(\"Change in Settings\"", page);
        Assert.Contains("ShowSection(\"recovery\")", page);
        // A way in, not a change: the link must not turn reviews on for anyone.
        Assert.DoesNotContain("ProgressReviewRounds =", page);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
