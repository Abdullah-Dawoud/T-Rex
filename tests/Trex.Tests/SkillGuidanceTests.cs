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
        // One line per skill: the guidance replaces the description, and nothing is said twice.
        Assert.Contains("- Demo skill: Use this when a folder of notes needs one page. (instructions:", prompt);
        Assert.DoesNotContain("Turns a folder of notes", prompt);
    }

    [Fact]
    public void A_skill_with_no_guidance_is_described_by_its_own_description()
    {
        var prompt = CliAgentAdapter.WithSkills("Do the work", [Skill("")]);
        Assert.Contains("- Demo skill: Turns a folder of notes into one summary. (instructions:", prompt);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(prompt, "Turns a folder of notes").Count);
    }
}
