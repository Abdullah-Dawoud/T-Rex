using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The team page added hidden requirements and declined services into one number, so the count could not be checked
/// against anything. Each is counted on its own.
/// </summary>
public sealed class TeamCounterTests
{
    [Fact]
    public void The_hidden_and_declined_counter_says_what_it_counts()
    {
        Assert.Equal("2 hidden, 1 declined", TeamsPage.HiddenAndDeclinedLabel(2, 1));
        Assert.Equal("3 hidden", TeamsPage.HiddenAndDeclinedLabel(3, 0));
        Assert.Equal("2 declined", TeamsPage.HiddenAndDeclinedLabel(0, 2));
        Assert.Equal("none", TeamsPage.HiddenAndDeclinedLabel(0, 0));
    }

    [Fact]
    public void The_team_card_names_what_its_numbers_count()
    {
        Assert.Equal("3 of 7 requirements ready", TeamsPage.ReadinessCountLabel(3, 7));
        Assert.Equal("1 required item missing", TeamsPage.MissingLabel(1));
        Assert.Equal("4 required items missing", TeamsPage.MissingLabel(4));
    }
}
