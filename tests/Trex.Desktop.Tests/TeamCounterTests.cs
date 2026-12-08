using Trex.Core.Teams;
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
    public void A_row_the_check_did_not_reach_is_listed_but_not_counted_as_set_up()
    {
        var required = new TeamRequirement(RequirementKind.Skill, "a-skill", "A skill", RequirementLevel.Required, "Why it is needed");
        var notChecked = new RequirementStatus(required, RequirementState.NeedsCheck, JobTeamService.NotCheckedDetail, null);
        var missing = new RequirementStatus(required, RequirementState.NotInstalled, "Not installed", null);
        var optional = new RequirementStatus(required with { Level = RequirementLevel.Optional }, RequirementState.NotInstalled, "Not installed", null);
        var ready = new RequirementStatus(required, RequirementState.Ready, "", null);
        // The badge, the button and the checklist heading all count NeedsSetUp, so a row that was never checked cannot make the
        // "to set up" number disagree with the "missing" number.
        Assert.True(TeamsPage.NeedsCheck(notChecked));
        Assert.False(TeamsPage.NeedsSetUp(notChecked));
        Assert.True(TeamsPage.NeedsSetUp(missing));
        Assert.False(TeamsPage.NeedsSetUp(optional));
        Assert.False(TeamsPage.NeedsSetUp(ready));
    }

    [Fact]
    public void The_team_card_names_what_its_numbers_count()
    {
        Assert.Equal("3 of 7 requirements ready", TeamsPage.ReadinessCountLabel(3, 7));
        Assert.Equal("1 item blocks this team", TeamsPage.ReadinessLine(1));
        Assert.Equal("6 items block this team", TeamsPage.ReadinessLine(6));
    }
}
