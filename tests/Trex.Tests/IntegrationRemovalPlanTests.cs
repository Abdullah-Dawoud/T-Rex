using Trex.Core.Integrations;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>Uninstalling an integration is confirmed with a plan that names the skills and saved keys it deletes, never the key values.</summary>
public sealed class IntegrationRemovalPlanTests
{
    [Fact]
    public void The_plan_names_the_skills_and_saved_keys_that_uninstalling_deletes()
    {
        using var sandbox = new Sandbox("removal-plan");
        var core = sandbox.Core();
        var entry = IntegrationCatalog.Get("remotion-skills")!;
        var skill = new InstalledSkill
        {
            Id = "placeholder-remotion-skill",
            Manifest = new SkillManifest
            {
                Id = "placeholder-remotion-skill", Name = "Placeholder Remotion skill",
                Source = new SkillSource { Repository = entry.Repository, BasePath = entry.SkillFolders[0] },
                Mcp = new McpSpec { SecretEnv = ["PLACEHOLDER_API_KEY", "UNSET_PLACEHOLDER_KEY"] },
            },
        };
        typeof(SkillManager).GetMethod("Upsert", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(core.Skills, [skill]);
        sandbox.Platform.SecureStore.Set(SkillManager.SecretKey(skill.Id, "PLACEHOLDER_API_KEY"), "placeholder-secret-value");

        var plan = core.Integrations.RemovalPlan(entry);

        Assert.Equal(["Placeholder Remotion skill"], plan.Skills);
        Assert.Equal(["Placeholder Remotion skill · PLACEHOLDER_API_KEY"], plan.Keys);
        var text = plan.Describe();
        Assert.Contains("Placeholder Remotion skill", text);
        Assert.Contains("PLACEHOLDER_API_KEY", text);
        Assert.Contains("cannot be recovered", text);
        Assert.DoesNotContain("placeholder-secret-value", text);
        Assert.DoesNotContain("UNSET_PLACEHOLDER_KEY", text);
        Assert.Contains(core.Skills.Installed(), installed => installed.Id == skill.Id);
    }
}
