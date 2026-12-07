using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 107: a live correction longer than 1500 characters was cut at 1500 and stored without a marker, so every later
/// agent prompt followed a sentence that stopped mid-thought, while the timeline showed a different, shorter copy.
/// </summary>
public sealed class SteeringTruncationTests
{
    [Fact]
    public async Task A_long_correction_reaches_the_agent_with_a_truncation_marker_and_the_timeline_shows_the_same_text()
    {
        using var box = new Sandbox("steer-truncation");
        var prompts = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        box.LeaderPlans("""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"brief","title":"Write brief","objective":"Write brief.txt","executor":"Codex","dependencies":[],"affected_files":["brief.txt"]}]}""");
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        var correction = "Use plain words. " + string.Concat(Enumerable.Repeat("Keep every heading short and clear. ", 60));
        Assert.True(correction.Length >= 2000);

        engine.Steer(correction);
        var note = Assert.Single(engine.SteeringNotes);
        Assert.StartsWith(correction[..RequestEngine.MaximumSteeringLength], note, StringComparison.Ordinal);
        Assert.Contains("[Message truncated by T-Rex", note, StringComparison.Ordinal);

        var session = await engine.RunAsync(default);
        Assert.Contains(session.Timeline, entry => entry.Text == "You (live): " + note);
        var all = string.Join("\n", Directory.GetFiles(prompts).Select(File.ReadAllText));
        Assert.Contains("[Message truncated by T-Rex", all, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_correction_is_kept_whole()
    {
        Assert.Equal("make the title blue", RequestEngine.SteeringText("  make the title blue "));
    }
}
