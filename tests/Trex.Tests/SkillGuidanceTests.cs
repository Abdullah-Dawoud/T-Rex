using Trex.Core.Agents;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The guidance line is what an agent reads before it decides whether a skill fits, so it is never blank. A catalogue entry always
/// carries guidance; a skill the person wrote or brought in themselves may not, and the description stands in for it rather than the
/// agent being handed a name and nothing else.
/// </summary>
public sealed class SkillGuidanceTests
{
    private static SkillContext Skill(string guidance) => new("demo", "Demo skill", "Turns a folder of notes into one summary.", "/skills/demo", null, guidance);

    [Fact]
    public void The_guidance_a_skill_carries_is_what_the_agent_reads()
    {
        var prompt = CliAgentAdapter.WithSkills("Do the work", [Skill("Use this when a folder of notes needs one page.")]);
        // The bullet names the skill and its description; the line under it is the guidance, and it is the guidance that is read as the fit.
        Assert.Contains("- Demo skill: Turns a folder of notes into one summary.", prompt);
        Assert.Contains("\n  Use this when a folder of notes needs one page.\n", prompt);
    }

    [Fact]
    public void A_skill_with_no_guidance_is_described_by_its_own_description()
    {
        var prompt = CliAgentAdapter.WithSkills("Do the work", [Skill("")]);
        Assert.Contains("\n  Turns a folder of notes into one summary.\n", prompt);
        Assert.DoesNotContain("\n  \n", prompt);
    }
}
