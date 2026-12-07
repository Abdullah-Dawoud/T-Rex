using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Live steering, the silent-call guard, cancel without lockout and the context breakdown.</summary>
public sealed class LiveControlTests
{
    private const string OnePlan = """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"brief","title":"Write brief","objective":"ROLE: planner\nWrite brief.txt","executor":"Antigravity","dependencies":[],"affected_files":["brief.txt"]}]}""";

    [Theory]
    [InlineData("are you still working or stuck?", true)]
    [InlineData("Are you still working?", true)]
    [InlineData("what's the status", true)]
    [InlineData("how long will this take?", true)]
    [InlineData("is it stuck", true)]
    [InlineData("speed this up, finish in under 3 minutes", false)]
    [InlineData("use a blue background instead", false)]
    [InlineData("make the video shorter", false)]
    [InlineData("", false)]
    public void A_status_question_is_told_apart_from_a_correction(string message, bool status) =>
        Assert.Equal(status, RequestEngine.IsStatusInquiry(message));

    [Fact]
    public async Task A_live_correction_reaches_every_prompt_that_starts_afterwards_and_status_changes_nothing()
    {
        using var box = new Sandbox("live-steer");
        var prompts = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        box.LeaderPlans(OnePlan);
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);

        var status = engine.Steer("are you still working or stuck?");
        Assert.Equal(SteerKind.Status, status.Kind);
        Assert.Contains("Elapsed", status.Text);
        Assert.Empty(engine.SteeringNotes);

        var correction = engine.Steer("finish in under 3 minutes");
        Assert.Equal(SteerKind.Correction, correction.Kind);
        Assert.Equal(["finish in under 3 minutes"], engine.SteeringNotes);

        var session = await engine.RunAsync(default);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("finish in under 3 minutes"));
        var all = string.Join("\n", Directory.GetFiles(prompts).Select(File.ReadAllText));
        Assert.Contains("LIVE UPDATES FROM THE USER", all);
        Assert.Contains("finish in under 3 minutes", all);
    }

    [Fact]
    public async Task A_call_that_goes_silent_is_stopped_and_the_task_moves_to_another_agent()
    {
        using var box = new Sandbox("stall-guard");
        box.Mode("agy", "hang-executor");
        box.LeaderPlans(OnePlan);
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        core.StallLimitOverride = TimeSpan.FromSeconds(2);
        var profile = core.SettingsStore.LoadProject(box.Project);
        var started = DateTime.UtcNow;
        var session = await core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity", "codex"]), profile, [], []).RunAsync(default);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(60), "the silent call was not stopped");
        Assert.Contains(session.Events, item => item.NativeType == "provider_stalled");
        var task = Assert.Single(session.Tasks);
        Assert.True(task.State == TaskState.Done, task.State + ": " + task.Error);
        Assert.Contains(session.Runs, run => run.TaskId == task.Id && run.Agent == "Codex");
    }

    [Fact]
    public void A_stopped_call_never_blocks_the_conversation_but_an_uncertain_write_still_does()
    {
        Assert.False(new RecoveryCheckpoint { WriteInspectionRequired = true, UserStopped = true }.BlocksWrites);
        Assert.False(new RecoveryCheckpoint { WriteInspectionRequired = true, Reason = "Provider execution cancelled." }.BlocksWrites);
        Assert.True(new RecoveryCheckpoint { WriteInspectionRequired = true, Reason = "Provider crashed mid-write." }.BlocksWrites);
        Assert.False(new RecoveryCheckpoint { WriteInspectionRequired = false }.BlocksWrites);
        // A failed run stays read-only even when the provider's own error text says "cancelled" or begins with "Stopped".
        Assert.True(new RecoveryCheckpoint { WriteInspectionRequired = true, StateRecorded = true, Reason = "The server cancelled the stream." }.BlocksWrites);
        Assert.True(new RecoveryCheckpoint { WriteInspectionRequired = true, StateRecorded = true, Reason = "Stopped responding mid-write." }.BlocksWrites);
    }

    [Fact]
    public void The_context_breakdown_adds_up_and_reports_a_headline()
    {
        var context = ContextBreakdown.Build(new ContextInputs
        {
            Window = 1_000_000,
            MessageChars = 4_000_000,
            SystemPromptChars = 40_000,
            SystemTools = ["Codex: ReadFiles", "Codex: WriteFiles"],
            DeferredMcpTools = ["a", "b", "c"],
            Skills = [("Writer", 8_000)],
            MemoryFiles = [("AGENTS.md", 4_000)],
        });
        Assert.Equal(1_000_000, context.Tokens("messages"));
        Assert.Equal(2 * ContextBreakdown.ToolDefinitionTokens, context.Tokens("system-tools"));
        Assert.Equal(3 * ContextBreakdown.ToolDefinitionTokens, context.Tokens("mcp-deferred"));
        Assert.Equal(context.Used, context.Items.Where(item => !item.Deferred).Sum(item => item.Tokens));
        Assert.True(context.NearLimit);
        Assert.Equal(0, context.Free);
        Assert.StartsWith("100% used", context.Headline);

        var small = ContextBreakdown.Build(new ContextInputs { Window = 1_000_000, MessageChars = 1_432_000 });
        Assert.Equal("36% used — 358K / 1M", small.Headline);
        Assert.False(small.NearLimit);
        Assert.Equal(small.Window - small.Used - small.AutocompleteBuffer, small.Free);
    }

    [Fact]
    public void Compaction_summarizes_each_turn_into_one_short_entry()
    {
        var turns = new[]
        {
            new Session { Request = "Make a 35 second ad", Status = SessionStatus.Partial, Outcome = new() { Reason = "Rendering stalled at step 7." } },
            new Session { Request = "Resume from step 7", Status = SessionStatus.Complete, Outcome = new() { Headline = "Video rendered." } },
        };
        var summary = ContextBreakdown.Summarize(turns, 600);
        Assert.Contains("Make a 35 second ad", summary);
        Assert.Contains("Rendering stalled at step 7.", summary);
        Assert.Contains("Resume from step 7", summary);
        Assert.True(summary.Length <= 600);
    }
}
