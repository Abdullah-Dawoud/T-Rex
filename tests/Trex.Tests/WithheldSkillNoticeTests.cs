using Trex.Core.Agents;
using Trex.Core.Sessions;

namespace Trex.Tests;

// Work order item 104: a chosen skill withheld from an agent left no timeline entry or reason.
public sealed class WithheldSkillNoticeTests
{
    [Fact]
    public async Task A_skill_pinned_to_another_agent_is_named_in_the_timeline_with_the_reason()
    {
        using var sandbox = new Sandbox("withheld-skill");
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""");
        var core = sandbox.Core();
        core.Settings.AgentSkills["antigravity"] = ["pinned-skill"];
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Hello", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile,
            [new SkillContext("pinned-skill", "Pinned Skill", "d", sandbox.Root, null), new SkillContext("shared", "Shared Skill", "d", sandbox.Root, null)], []);

        await engine.RunAsync(CancellationToken.None);

        var notices = engine.Session.Timeline.Where(entry => entry.Kind == TimelineKind.Warning && entry.Text.Contains("was not given to", StringComparison.Ordinal)).ToList();
        var pinned = Assert.Single(notices, entry => entry.Text.Contains("Pinned Skill", StringComparison.Ordinal));
        Assert.Contains("pinned to other agents", pinned.Text);
        // The test skill folder holds no real skill, so the dispatch check rejects the unpinned skill too; that drop is named as well.
        var shared = Assert.Single(notices, entry => entry.Text.Contains("Shared Skill", StringComparison.Ordinal));
        Assert.Contains("did not pass the check", shared.Text);
    }

    [Fact]
    public void Each_withheld_skill_has_a_reason_and_a_given_skill_has_none()
    {
        using var sandbox = new Sandbox("withheld-reason");
        var core = sandbox.Core();
        core.Settings.AgentSkills["antigravity"] = ["pinned-skill"];
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Hello", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        var codex = core.BuildMembers(profile, agentIds: ["codex"]).Single();

        Assert.Contains("pinned to other agents", engine.SkillWithheldReason("pinned-skill", codex, null));
        Assert.Contains("did not pass", engine.SkillWithheldReason("shared", codex, new HashSet<string>()));
        Assert.Equal("", engine.SkillWithheldReason("shared", codex, new HashSet<string> { "shared" }));
    }
}
