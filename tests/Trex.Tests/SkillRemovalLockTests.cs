using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>Item 178: a locked file threw out of removal and left a half-deleted skill.</summary>
public class SkillRemovalLockTests
{
    [Fact]
    public void A_locked_file_keeps_the_skill_registered_and_names_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new Sandbox("skill-remove-lock");
        var core = sandbox.Core();
        var folder = Path.Combine(sandbox.Root, "lock-fixture");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: lock-fixture\ndescription: Removal fixture.\n---\nRead evidence.");
        var skill = core.Skills.AddFromFolder(folder);
        var installed = Path.Combine(sandbox.Platform.Paths.Skills, skill.Id, "SKILL.md");

        using (File.Open(installed, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<SkillRemovalException>(() => core.Skills.Remove(skill.Id));
            Assert.Contains(skill.Manifest.Name, error.Message);
            Assert.Contains(core.Skills.Installed(), item => item.Id == skill.Id);
        }

        core.Skills.Remove(skill.Id);
        Assert.DoesNotContain(core.Skills.Installed(), item => item.Id == skill.Id);
    }
}
