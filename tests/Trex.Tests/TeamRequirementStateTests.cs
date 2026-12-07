using Trex.Core.Skills;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>Item 188: Teams page decisions were made by matching words in messages.</summary>
public class TeamRequirementStateTests
{
    [Fact]
    public void A_free_skill_is_named_by_id_and_exists_in_the_catalog()
    {
        using var box = new Sandbox("free-skill");
        var catalog = new SkillManager(box.Platform).Catalog().Skills.Select(skill => skill.Id).ToHashSet();
        var named = JobTeamCatalog.All.SelectMany(team => team.Requirements).Where(requirement => requirement.FreeSkillId.Length > 0).ToList();
        Assert.NotEmpty(named);
        Assert.All(named, requirement => Assert.Contains(requirement.FreeSkillId, catalog));
    }
}
