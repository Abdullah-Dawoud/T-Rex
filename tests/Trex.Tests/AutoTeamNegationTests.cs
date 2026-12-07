using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 78: only the literal "no script" or "no copy" was read as declining the advertising team; "without a script",
/// "skip the copy" and "don't write any copy" still added the team that writes exactly that.
/// </summary>
public sealed class AutoTeamNegationTests
{
    private const string Production = "Make an advertising commercial video with a voice-over";

    [Theory]
    [InlineData("no script")]
    [InlineData("without a script")]
    [InlineData("skip the copy")]
    [InlineData("don't write any copy")]
    [InlineData("do not need a script")]
    [InlineData("we don’t want copy")]
    [InlineData("leave out the voice-over script")]
    public void A_declined_script_or_copy_does_not_add_the_advertising_team(string negation)
    {
        Assert.True(AutoTeams.DeclinesCopy(negation));
        Assert.DoesNotContain("advertising-marketing", AutoTeams.Select($"{Production}, {negation}").TeamIds);
    }

    [Theory]
    [InlineData("write a script for the ad")]
    [InlineData("the copy should be short")]
    [InlineData("no music, but a strong script")]
    public void A_wanted_script_or_copy_still_adds_the_advertising_team(string wording)
    {
        Assert.False(AutoTeams.DeclinesCopy(wording));
        Assert.Contains("advertising-marketing", AutoTeams.Select($"{Production}, {wording}").TeamIds);
    }
}
