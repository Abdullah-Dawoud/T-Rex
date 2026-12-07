using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>A requirement the time budget did not reach is reported as not checked, never as missing; a full check reaches it.</summary>
public sealed class TeamReadinessBudgetTests
{
    private static JobTeam Team() => new()
    {
        Id = "placeholder-team", Name = "Placeholder team", Summary = "",
        Requirements = [new(RequirementKind.Skill, "no-such-skill-placeholder", "Placeholder skill", RequirementLevel.Required, "")],
    };

    [Fact]
    public void An_exhausted_budget_is_not_checked_rather_than_missing()
    {
        using var sandbox = new Sandbox("team-budget");
        var statuses = sandbox.Core().Teams.Check(Team(), TimeSpan.Zero);
        var status = Assert.Single(statuses);
        Assert.True(JobTeamService.IsUnchecked(status));
        Assert.Equal(0, JobTeamService.Progress(statuses).RequiredMissing);
    }

    [Fact]
    public void A_full_check_reaches_every_requirement()
    {
        using var sandbox = new Sandbox("team-full-check");
        var statuses = sandbox.Core().Teams.Check(Team(), TimeSpan.MaxValue);
        var status = Assert.Single(statuses);
        Assert.False(JobTeamService.IsUnchecked(status));
        Assert.Equal(RequirementState.Missing, status.State);
        Assert.Equal(1, JobTeamService.Progress(statuses).RequiredMissing);
    }
}
