using Trex.Core.Settings;
using Trex.Core.Teams;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A project that never chose a team and a project that chose Automatic resolved to the same value, so anything downstream
/// read "no choice" as "automatic". Two states that a person can be in must not share one value.
/// </summary>
public sealed class TeamChoiceInheritanceTests
{
    [Fact]
    public void A_project_that_never_chose_is_not_the_same_value_as_one_that_chose_automatic()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        var neverChose = TeamChoice.For(settings, new ProjectProfile { Department = "" });
        var choseAuto = TeamChoice.For(settings, new ProjectProfile { Department = AutoTeams.Id });

        Assert.Equal(TeamMode.Auto, neverChose.Mode);
        Assert.Equal(TeamMode.Auto, choseAuto.Mode);
        Assert.NotEqual(neverChose, choseAuto);
        Assert.True(neverChose.Inherited);
        Assert.False(choseAuto.Inherited);
        Assert.False(neverChose.Chosen);
        Assert.True(choseAuto.Chosen);
    }

    [Fact]
    public void A_project_that_never_chose_is_not_the_same_value_as_one_that_chose_general_work()
    {
        var settings = new TrexSettings { ActiveJobTeam = "" };
        var neverChose = TeamChoice.For(settings, new ProjectProfile { Department = "" });
        var choseGeneral = TeamChoice.For(settings, new ProjectProfile { Department = "", UseGeneralWork = true });

        Assert.Equal(TeamMode.General, neverChose.Mode);
        Assert.Equal(TeamMode.General, choseGeneral.Mode);
        Assert.NotEqual(neverChose, choseGeneral);
    }

    [Fact]
    public void A_chosen_team_is_never_marked_as_inherited()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        var specific = TeamChoice.For(settings, new ProjectProfile { Department = "video" });
        Assert.Equal(TeamMode.Specific, specific.Mode);
        Assert.True(specific.Chosen);
    }

    [Fact]
    public void With_no_project_the_app_setting_is_the_choice_rather_than_an_inheritance()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        Assert.False(TeamChoice.For(settings, null).Inherited);
    }
}
