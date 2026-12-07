using Trex.Core.Skills;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 174: a new install (every permission "ask each time") showed a warning on the Installed tab.</summary>
public sealed class SkillStateLookTests
{
    private static InstalledSkill With(PermissionChoice choice) => new()
    {
        Id = "fixture", Manifest = new SkillManifest { Id = "fixture", Name = "Fixture" },
        PermissionChoices = new() { [SkillPermission.ReadFiles] = choice },
    };

    private static SkillState State(SkillReadiness readiness) => new(readiness, "", []);

    [Fact]
    public void A_new_install_is_a_neutral_note()
    {
        Assert.Equal(("Approval required", Tone.Neutral), SkillsPage.StateLook(State(SkillReadiness.Ready), With(PermissionChoice.AskEachTime)));
        Assert.Equal(("Needs permission", Tone.Warning), SkillsPage.StateLook(State(SkillReadiness.Ready), With(PermissionChoice.Deny)));
        Assert.Equal(("Configured", Tone.Info), SkillsPage.StateLook(State(SkillReadiness.Ready), With(PermissionChoice.AlwaysAllow)));
    }

    [Theory]
    [InlineData(SkillReadiness.Disabled)]
    [InlineData(SkillReadiness.AccountRequired)]
    [InlineData(SkillReadiness.Broken)]
    public void A_more_important_state_wins(SkillReadiness readiness) =>
        Assert.NotEqual("Needs permission", SkillsPage.StateLook(State(readiness), With(PermissionChoice.Deny)).Text);
}
