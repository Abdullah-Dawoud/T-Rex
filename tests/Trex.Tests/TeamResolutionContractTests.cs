using Trex.Core.Settings;
using Trex.Core.Teams;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// DepartmentCustomization.Resolve answers which team, not whether one was chosen: it returns null for Automatic and for general
/// work, and a team only when one specific team is in use. The mode lives in TeamChoice. This pins that contract so the null is
/// not later "fixed" into a value by someone reading it as a bug.
/// </summary>
public sealed class TeamResolutionContractTests
{
    [Fact]
    public void Automatic_has_no_single_team()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        Assert.Null(DepartmentCustomization.Resolve(settings, new ProjectProfile { Department = AutoTeams.Id }));
        Assert.Equal(TeamMode.Auto, TeamChoice.For(settings, new ProjectProfile { Department = AutoTeams.Id }).Mode);
    }

    [Fact]
    public void General_work_has_no_single_team()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        var project = new ProjectProfile { Department = "", UseGeneralWork = true };
        Assert.Null(DepartmentCustomization.Resolve(settings, project));
        Assert.Equal(TeamMode.General, TeamChoice.For(settings, project).Mode);
    }

    [Fact]
    public void One_specific_team_is_returned_and_the_choice_says_specific()
    {
        var settings = new TrexSettings();
        var id = DepartmentCustomization.All(settings).First().Id;
        var project = new ProjectProfile { Department = id };
        Assert.Equal(id, DepartmentCustomization.Resolve(settings, project)?.Id);
        Assert.Equal(TeamMode.Specific, TeamChoice.For(settings, project).Mode);
    }

    [Fact]
    public void A_null_resolution_never_means_nothing_was_chosen()
    {
        var settings = new TrexSettings { ActiveJobTeam = AutoTeams.Id };
        var choseAuto = new ProjectProfile { Department = AutoTeams.Id };
        var neverChose = new ProjectProfile { Department = "" };
        Assert.Null(DepartmentCustomization.Resolve(settings, choseAuto));
        Assert.Null(DepartmentCustomization.Resolve(settings, neverChose));
        Assert.NotEqual(TeamChoice.For(settings, choseAuto), TeamChoice.For(settings, neverChose));
    }
}
