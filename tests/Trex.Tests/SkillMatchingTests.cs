using Trex.Core.Orchestration;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>Skills are matched by registration and the user's choice, never by words in the request.</summary>
public class SkillMatchingTests
{
    private static InstalledSkill Installed(string id, bool enabled = true, string disabledReason = "", bool explicitOnly = false) =>
        new() { Id = id, Enabled = enabled, DisabledReason = disabledReason, Manifest = new SkillManifest { Id = id, Name = id, Description = "d", ExplicitInvocationOnly = explicitOnly, InvocationCommand = explicitOnly ? "/" + id : "" } };

    [Theory]
    [InlineData("hi")]
    [InlineData("what can u do for me ?")]
    [InlineData("Merge these pdf files")]
    [InlineData("Export the Blender scene as glb")]
    [InlineData("Make a 10 second reel with animated titles")]
    public void No_request_wording_supplies_a_skill(string request)
    {
        var skills = new[] { Installed("pdf-documents"), Installed("custom-blender-export"), Installed("custom-remotion-render"), Installed("some-unknown-specialist-skill") };
        Assert.Empty(SkillSelection.Resolve(skills, request, null));
    }

    [Fact]
    public void Candidates_are_every_enabled_usable_skill_inside_the_project_policy()
    {
        var skills = new[] { Installed("a"), Installed("b", enabled: false), Installed("c", disabledReason: "needs a tool"), Installed("d"), Installed("e", explicitOnly: true) };
        Assert.Equal(["a", "d"], SkillSelection.Candidates(skills, null, null).Select(skill => skill.Id));
        Assert.Equal(["a"], SkillSelection.Candidates(skills, ["a", "b", "c", "e"], null).Select(skill => skill.Id));
    }

    [Fact]
    public void A_skill_with_its_own_command_is_used_only_when_the_user_types_that_command()
    {
        var skills = new[] { Installed("style", explicitOnly: true) };
        Assert.Empty(SkillSelection.Resolve(skills, "make it short", null));
        Assert.Equal(["style"], SkillSelection.Resolve(skills, "/style\nmake it short", null));
    }

    [Fact]
    public void User_additions_and_removals_are_the_only_other_inputs()
    {
        var skills = new[] { Installed("a"), Installed("b") };
        Assert.Equal(["a"], SkillSelection.Resolve(skills, "hi", new Dictionary<string, bool> { ["a"] = true, ["b"] = false }));
        Assert.Empty(SkillSelection.Resolve(skills, "hi", new Dictionary<string, bool> { ["missing"] = true }));
    }

    [Fact]
    public void An_override_does_not_add_a_skill_the_user_turned_off()
    {
        // Work order item 105: the override branch did not apply the Enabled test.
        var skills = new[] { Installed("on"), Installed("off", enabled: false), Installed("off-command", enabled: false, explicitOnly: true) };
        Assert.Equal(["on"], SkillSelection.Resolve(skills, "/off-command hi", new Dictionary<string, bool> { ["on"] = true, ["off"] = true, ["off-command"] = true }));
    }
}
