using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>Confidence and consumption are two user percentages on a 10-step scale. Routing uses them and the measured quota.</summary>
public sealed class ConfidenceConsumptionRoutingTests
{
    // ------------------------------------------------------------ slider steps

    [Theory]
    [InlineData(10, true)] [InlineData(50, true)] [InlineData(100, true)]
    [InlineData(0, false)] [InlineData(5, false)] [InlineData(15, false)] [InlineData(95, false)] [InlineData(110, false)] [InlineData(-10, false)]
    public void Only_the_ten_slider_steps_are_valid(int value, bool valid)
    {
        Assert.Equal(valid, RoutingScale.IsValid(value));
        if (valid) Assert.Equal(value, RoutingScale.Require(value, "x"));
        else Assert.Throws<ArgumentOutOfRangeException>(() => RoutingScale.Require(value, "x"));
    }

    [Fact]
    public void The_scale_is_exactly_ten_to_one_hundred_in_tens()
    {
        Assert.Equal([10, 20, 30, 40, 50, 60, 70, 80, 90, 100], RoutingScale.Values);
        Assert.Equal(50, RoutingScale.DefaultConfidence);
        Assert.Equal(100, RoutingScale.DefaultConsumption);
        var options = new AgentOptions();
        Assert.Equal(50, options.Confidence);
        Assert.Equal(100, options.Consumption);
    }

    [Theory]
    [InlineData(1, 10)] [InlineData(4, 10)] [InlineData(14, 10)] [InlineData(15, 20)] [InlineData(54, 50)] [InlineData(55, 60)] [InlineData(100, 100)] [InlineData(250, 100)] [InlineData(-5, 10)]
    public void An_old_value_is_moved_to_the_nearest_step_when_it_is_read(int stored, int expected)
    {
        Assert.Equal(expected, RoutingScale.Snap(stored));
        var read = JsonSerializer.Deserialize<AgentOptions>($"{{\"Confidence\":{stored},\"Consumption\":{stored}}}")!;
        Assert.Equal(expected, read.Confidence);
        Assert.Equal(expected, read.Consumption);
        Assert.True(RoutingScale.IsValid(new AgentOptions { Confidence = stored }.Confidence));
    }

    // ------------------------------------------------------------ tiers

    [Theory]
    [InlineData(100, DifficultyTier.Hard)] [InlineData(80, DifficultyTier.Hard)] [InlineData(71, DifficultyTier.Hard)]
    [InlineData(70, DifficultyTier.Moderate)] [InlineData(60, DifficultyTier.Moderate)] [InlineData(50, DifficultyTier.Moderate)]
    [InlineData(40, DifficultyTier.Routine)] [InlineData(30, DifficultyTier.Routine)] [InlineData(25, DifficultyTier.Routine)]
    [InlineData(20, DifficultyTier.Filler)] [InlineData(10, DifficultyTier.Filler)]
    public void Confidence_tiers_follow_the_documented_boundaries(int confidence, DifficultyTier tier) =>
        Assert.Equal(tier, ConfidenceTiers.Of(confidence));

    // ------------------------------------------------------------ routing by tier and remaining consumption

    private static RoutingCandidate Agent(string id, int confidence, int limit = 100, double? used = null) => new(id, confidence, limit, used);

    [Fact]
    public void Hard_work_goes_to_high_confidence_and_simple_work_to_low_confidence()
    {
        var strong = Agent("strong", 90);
        var weak = Agent("weak", 20);
        // Work order item 102: the engine orders by TierDistance (the unused TaskRouter.Rank was removed).
        Assert.True(TaskRouter.TierDistance(strong, DifficultyTier.Hard) < TaskRouter.TierDistance(weak, DifficultyTier.Hard));
        Assert.True(TaskRouter.TierDistance(weak, DifficultyTier.Filler) < TaskRouter.TierDistance(strong, DifficultyTier.Filler));
        Assert.True(TaskRouter.TierDistance(weak, DifficultyTier.Routine) < TaskRouter.TierDistance(strong, DifficultyTier.Routine));
    }

    [Fact]
    public void Among_agents_of_one_tier_the_most_remaining_consumption_goes_first()
    {
        var tired = Agent("tired", 20, used: 80);
        var fresh = Agent("fresh", 20, used: 10);
        Assert.Equal(TaskRouter.TierDistance(fresh, DifficultyTier.Filler), TaskRouter.TierDistance(tired, DifficultyTier.Filler));
        Assert.True(fresh.RemainingPercent > tired.RemainingPercent);
    }

    [Fact]
    public void An_agent_with_no_spendable_consumption_stops_receiving_tasks_and_the_router_moves_on()
    {
        var weak = Agent("weak", 20, limit: 50, used: 50);
        var strong = Agent("strong", 90);
        Assert.True(weak.Exhausted);
        Assert.Equal(0, weak.RemainingPercent);
        Assert.False(strong.Exhausted);
    }

    [Fact]
    public void An_unknown_quota_is_never_invented_and_never_counts_as_exhausted()
    {
        var unknown = Agent("local", 20, limit: 30, used: null);
        Assert.Null(unknown.RemainingPercent);
        Assert.False(unknown.Exhausted);
        Assert.Equal(30, unknown.RemainingPercent ?? unknown.ConsumptionLimit);
    }

    // ------------------------------------------------------------ project override

    [Fact]
    public void A_project_value_wins_over_the_global_value_and_the_result_says_so()
    {
        var settings = new TrexSettings();
        settings.AgentOptions["codex"] = new AgentOptions { Confidence = 40, Consumption = 70 };
        var project = new ProjectProfile();
        var global = RoutingResolver.Resolve(settings, project, "codex");
        Assert.Equal((40, RoutingSource.Global, 70, RoutingSource.Global), (global.Confidence, global.ConfidenceSource, global.Consumption, global.ConsumptionSource));
        project.AgentRouting["codex"] = new AgentRoutingOverride { Confidence = 90 };
        var mixed = RoutingResolver.Resolve(settings, project, "codex");
        Assert.Equal((90, RoutingSource.Project, 70, RoutingSource.Global), (mixed.Confidence, mixed.ConfidenceSource, mixed.Consumption, mixed.ConsumptionSource));
        Assert.Contains("this project's setting wins", mixed.Explain);
        Assert.Equal(50, RoutingResolver.Resolve(settings, null, "unknown-agent").Confidence);
    }

    // ------------------------------------------------------------ measured side

    [Fact]
    public void Counters_and_the_success_rate_come_only_from_recorded_events_and_never_touch_the_setting()
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-agent-ledger-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var ledger = new AgentLedger(path);
            Assert.Null(ledger.Counters("a").SuccessRate);
            Assert.Null(ledger.Counters("a").AverageSeconds);
            ledger.Assigned("a", retry: false); ledger.Assigned("a", retry: false); ledger.Assigned("a", retry: true);
            ledger.Finished("a", success: true, seconds: 10); ledger.Finished("a", success: false, seconds: 30);
            ledger.Called("a", new UsageReport { InputTokens = 100, OutputTokens = 50 });
            var counters = new AgentLedger(path).Counters("a");
            Assert.Equal((2, 1, 1, 1), (counters.Assigned, counters.Completed, counters.Failed, counters.Retried));
            Assert.Equal(0.5, counters.SuccessRate);
            Assert.Equal(20, counters.AverageSeconds);
            Assert.Equal(150, counters.TokensUsed);
            Assert.Equal(50, new AgentOptions().Confidence);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Quota_is_taken_from_the_provider_report_and_is_unknown_when_none_exists()
    {
        var ledger = new AgentLedger();
        Assert.Null(ledger.QuotaUsedPercent("codex"));
        ledger.SetQuota("codex", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota, Windows = [new("5-hour", 35, null), new("Weekly", 62, null)] });
        Assert.Equal(62, ledger.QuotaUsedPercent("codex"));
        ledger.SetQuota("codex", AccountUsage.NotReported());
        Assert.Null(ledger.QuotaUsedPercent("codex"));
        // A window that has reset since it was read no longer holds the agent back.
        ledger.SetQuota("codex", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota,
            Windows = [new("5-hour", 100, DateTimeOffset.UtcNow.AddMinutes(-1)), new("Weekly", 40, DateTimeOffset.UtcNow.AddDays(2))] });
        Assert.Equal(40, ledger.QuotaUsedPercent("codex"));
        ledger.SetQuota("local", new AccountUsage { Reported = true, Origin = UsageOrigin.LocalRuntime, Windows = [new("x", 99, null)] });
        Assert.Null(ledger.QuotaUsedPercent("local"));
    }

    // ------------------------------------------------------------ engine: the router actually uses it

    private const string Plan = """
        {"goal_status":"CONTINUE","reason":"Split the work.","tasks":[
          {"id":"t1","title":"Rename a variable","objective":"Rename one variable","executor":"Auto","difficulty":"trivial","dependencies":[],"affected_files":[]},
          {"id":"t2","title":"Fix a typo","objective":"Fix one typo","executor":"Auto","difficulty":"trivial","dependencies":[],"affected_files":[]},
          {"id":"t3","title":"Design the locking model","objective":"Design the locking model","executor":"Auto","difficulty":"hard","dependencies":[],"affected_files":[]}]}
        """;

    private static async Task<Session> RunAsync(Sandbox box, AgentLedger ledger, Dictionary<string, int> confidence, Dictionary<string, int> consumption)
    {
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: invocation => new AgentRunResult
        {
            Outcome = RunOutcome.Ok,
            Text = invocation.Prompt.Contains("YOUR ASSIGNMENT:") ? """{"result":"done"}"""
                : invocation.Prompt.Contains("\"status\":\"done\"") || invocation.Prompt.Contains("TASK RESULTS:\n[{") ? """{"goal_status":"COMPLETE","reason":"All done.","verification":"all tasks finished","tasks":[]}""" : Plan,
        });
        var strong = FixtureAdapter.Member(box.Platform, "strong", true, run: _ => new AgentRunResult { Outcome = RunOutcome.Ok, Text = """{"result":"done"}""" });
        var weak = FixtureAdapter.Member(box.Platform, "weak", true, run: _ => new AgentRunResult { Outcome = RunOutcome.Ok, Text = """{"result":"done"}""" });
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Do three small things.", Leader = lead, Members = [lead, strong, weak],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            Confidence = confidence, Consumption = consumption, Ledger = ledger,
        }, new AgentRegistry(box.Platform, [lead.Adapter, strong.Adapter, weak.Adapter]), new ScriptedHost(), store);
        return await engine.RunAsync(default);
    }

    [Fact]
    public async Task An_agent_set_to_confidence_20_gets_the_simple_tasks_and_the_strong_agent_gets_the_hard_one()
    {
        using var box = new Sandbox("routing-tier");
        var session = await RunAsync(box, new AgentLedger(), new() { ["lead"] = 50, ["strong"] = 90, ["weak"] = 20 }, []);
        Assert.Equal("weak", session.Tasks.Single(task => task.Title == "Rename a variable").Agent);
        Assert.Equal("weak", session.Tasks.Single(task => task.Title == "Fix a typo").Agent);
        Assert.Equal("strong", session.Tasks.Single(task => task.Title == "Design the locking model").Agent);
    }

    [Fact]
    public async Task A_leader_that_names_itself_as_executor_does_not_keep_the_work_the_router_gives_it_to_the_agent_with_room()
    {
        using var box = new Sandbox("routing-leader-habit");
        var plan = """{"goal_status":"CONTINUE","reason":"one page","verification":"","tasks":[{"id":"t1","title":"Build a page","objective":"Build one small page","executor":"lead","difficulty":"routine","dependencies":[],"affected_files":["page.html"]}]}""";
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: invocation => new AgentRunResult
        {
            Outcome = RunOutcome.Ok,
            Text = invocation.Prompt.Contains("YOUR ASSIGNMENT:") ? """{"result":"done"}"""
                : invocation.Prompt.Contains("TASK RESULTS:\n[{") ? """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""" : plan,
        });
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => new AgentRunResult { Outcome = RunOutcome.Ok, Text = """{"result":"done"}""" });
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Make a small page.", Leader = lead, Members = [lead, worker],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            Confidence = new Dictionary<string, int> { ["lead"] = 100, ["worker"] = 30 }, Consumption = new Dictionary<string, int> { ["lead"] = 20, ["worker"] = 100 }, Ledger = new AgentLedger(),
        }, new AgentRegistry(box.Platform, [lead.Adapter, worker.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        var session = await engine.RunAsync(default);
        Assert.Equal("worker", session.Tasks.Single(task => task.Title == "Build a page").Agent);
    }

    [Fact]
    public async Task When_the_provider_reports_the_quota_used_up_the_agent_receives_no_task_and_the_router_moves_on()
    {
        using var box = new Sandbox("routing-exhausted");
        var ledger = new AgentLedger();
        ledger.SetQuota("weak", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota, Windows = [new("5-hour", 60, null)] });
        var session = await RunAsync(box, ledger, new() { ["lead"] = 50, ["strong"] = 90, ["weak"] = 20 }, new() { ["weak"] = 60 });
        Assert.DoesNotContain(session.Tasks, task => task.Agent == "weak");
        Assert.All(session.Tasks.Where(task => task.Title != "Design the locking model"), task => Assert.Equal("lead", task.Agent));
        Assert.Equal("strong", session.Tasks.Single(task => task.Title == "Design the locking model").Agent);
    }

    [Fact]
    public async Task Counters_are_recorded_from_the_run()
    {
        using var box = new Sandbox("routing-counters");
        var ledger = new AgentLedger();
        await RunAsync(box, ledger, new() { ["lead"] = 50, ["strong"] = 90, ["weak"] = 20 }, []);
        Assert.Equal(2, ledger.Counters("weak").Assigned);
        Assert.Equal(2, ledger.Counters("weak").Completed);
        Assert.Equal(1.0, ledger.Counters("weak").SuccessRate);
        Assert.Equal(1, ledger.Counters("strong").Completed);
    }
}
