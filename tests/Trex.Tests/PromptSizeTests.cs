using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Xunit.Abstractions;

namespace Trex.Tests;

/// <summary>Prompt sizes T-Rex sends before and after the 2.3 changes, on a project of 250 files.</summary>
public class PromptSizeTests(ITestOutputHelper output)
{
    private static async Task<int> PromptLength(string request, ChatMode mode, string role, string[]? skills = null)
    {
        using var sandbox = new Sandbox("tokens");
        for (var index = 0; index < 250; index++)
        {
            var folder = Path.Combine(sandbox.Project, "src", "module" + index / 25);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"file{index}.js"), "export const x = 1;");
        }
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var context = (skills ?? []).Select(id => new Trex.Core.Agents.SkillContext(id, id, "Skill " + id, Path.Combine(sandbox.Home, "skills", id), null)).ToList();
        var engine = core.CreateRequest(sandbox.Project, request, new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, context, [], mode: mode);
        await engine.RunAsync(CancellationToken.None);
        var line = sandbox.FakeLog().First(entry => entry.Contains($"|{role}|"));
        return int.Parse(line.Split('|')[2]);
    }

    [Fact]
    public async Task Quick_routes_and_leader_prompts_are_smaller()
    {
        var leader = await PromptLength("what is this project?", ChatMode.Build, "leader");
        var ask = await PromptLength("what is this project?", ChatMode.Auto, "direct");
        var hi = await PromptLength("hi", ChatMode.Auto, "direct");
        output.WriteLine($"Leader prompt: {leader} chars; direct answer: {ask} chars; chat: {hi} chars.");
        // The direct answer carries one line on what the chat can draw and one on when its words arrive; the leader, who answers in JSON, does not.
        Assert.True(ask < leader * 0.45, $"{ask} vs {leader}");
        // A greeting stays small; it carries one line about T-Rex and Spino so any agent can explain the app when asked.
        Assert.True(hi < 900, $"{hi}");
    }

    [Fact]
    public async Task The_planning_prompt_is_general_and_holds_no_examples()
    {
        using var sandbox = new Sandbox("planning-text");
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "open my mail", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], mode: ChatMode.Build);
        await engine.RunAsync(CancellationToken.None);
        var line = sandbox.FakeLog().First(entry => entry.Contains("|leader|"));
        // The project's own path is named once, and its length is the computer's, not the prompt's.
        var size = int.Parse(line.Split('|')[2]) - sandbox.Project.Length;
        output.WriteLine($"Planning prompt of an empty project: {size} chars, and a path of {sandbox.Project.Length}.");
        Assert.True(size < 4500, $"{size}");
    }
}
