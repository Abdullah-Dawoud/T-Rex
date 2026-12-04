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
        // Direct answers come from Ask mode; in Auto the planner reads every request.
        var ask = await PromptLength("what is this project?", ChatMode.Ask, "direct");
        var hi = await PromptLength("hi", ChatMode.Ask, "direct");
        output.WriteLine($"Leader prompt: {leader} chars; direct answer: {ask} chars; chat: {hi} chars.");
        // Ask mode carries the T-Rex identity and the team and style notes, so the margin is smaller than the old small-talk route.
        Assert.True(ask < leader * 0.7, $"{ask} vs {leader}");
        Assert.True(hi < leader * 0.7, $"{hi} vs {leader}");
    }
}
