using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// What the agent actually receives when a skill is active. The skill carries a token that can only come from its text, the fake agent
/// records the exact prompt it was handed, and the check reads that record. It says nothing about whether a model obeys the skill.
/// </summary>
public sealed class SkillInjectionFixtureTests
{
    private const string Token = "SKILL-TOKEN-7Q4";

    [Theory]
    [InlineData("codex")]
    [InlineData("opencode")]
    [InlineData("claude-code")]
    [InlineData("gemini-cli")]
    [InlineData("antigravity")]
    [InlineData("hermes")]
    public async Task An_active_skill_reaches_the_agent_that_is_dispatched(string agentId)
    {
        using var sandbox = new Sandbox("skill-injection-" + agentId);
        var prompts = Path.Combine(sandbox.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        try
        {
            var core = sandbox.Core();
            // Installed through SkillManager, so the per-provider validator resolves it and the adapter check is the only thing left.
            var folder = Path.Combine(sandbox.Root, "fixture-skill");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SKILL.md"),
                "---\nname: Fixture Skill\ndescription: A skill used to prove injection.\n---\nThe token is " + Token + ".\n");
            var installed = core.Skills.AddFromFolder(folder);
            var skill = new SkillContext(installed.Id, "Fixture Skill", "A skill used to prove injection.", folder, "The token is " + Token + ".");
            core.Settings.Leader = agentId;
            var profile = core.SettingsStore.LoadProject(sandbox.Project);
            var members = core.BuildMembers(profile, agentIds: [agentId]);
            Assert.NotEmpty(members);
            var engine = core.CreateRequest(sandbox.Project, "Which token does the active skill carry?", new ScriptedHost(), members, profile, [skill], [],
                mode: Trex.Core.Orchestration.ChatMode.Ask);
            await engine.RunAsync(CancellationToken.None);

            var received = Directory.Exists(prompts)
                ? string.Join("\n", Directory.GetFiles(prompts).OrderBy(path => path, StringComparer.Ordinal).Select(File.ReadAllText))
                : "";
            Assert.True(received.Contains(Token, StringComparison.Ordinal) || received.Contains("Fixture Skill", StringComparison.Ordinal),
                $"{agentId} received {received.Length} characters and none of them carry the active skill.");
            // The chat carries the per-agent record the screen reads, so a skill is shown against a named agent rather than the request.
            Assert.Contains(engine.Session.SkillDelivery, entry => entry.Agent == agentId && entry.Given && entry.SkillName == "Fixture Skill");
        }
        finally { Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", null); }
    }

    [Fact]
    public async Task A_skill_pinned_to_another_agent_is_recorded_as_withheld_with_its_reason()
    {
        using var sandbox = new Sandbox("skill-withheld-hermes");
        var prompts = Path.Combine(sandbox.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        try
        {
            var core = sandbox.Core();
            var folder = Path.Combine(sandbox.Root, "fixture-skill");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SKILL.md"),
                "---\nname: Fixture Skill\ndescription: A skill used to prove injection.\n---\nThe token is " + Token + ".\n");
            var installed = core.Skills.AddFromFolder(folder);
            core.Settings.AgentSkills["codex"] = [installed.Id];
            var skill = new SkillContext(installed.Id, "Fixture Skill", "A skill used to prove injection.", folder, "The token is " + Token + ".");
            core.Settings.Leader = "hermes";
            var profile = core.SettingsStore.LoadProject(sandbox.Project);
            var members = core.BuildMembers(profile, agentIds: ["hermes"]);
            Assert.NotEmpty(members);
            var engine = core.CreateRequest(sandbox.Project, "Which token does the active skill carry?", new ScriptedHost(), members, profile, [skill], [],
                mode: Trex.Core.Orchestration.ChatMode.Ask);
            await engine.RunAsync(CancellationToken.None);

            var entry = Assert.Single(engine.Session.SkillDelivery, item => item.Agent == "hermes" && item.Skill == installed.Id);
            Assert.False(entry.Given);
            Assert.Contains("pinned to other agents", entry.Reason);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", null); }
    }
}
