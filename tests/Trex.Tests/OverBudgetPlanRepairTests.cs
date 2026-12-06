using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 52: a plan over the task budget threw from AddPlannedTasks, outside the plan-repair loop, so an ordinary planning mistake
/// ended the request as "T-Rex hit an internal error" with no tasks. It is now an invalid plan and the leader gets the repair prompt.
/// </summary>
public sealed class OverBudgetPlanRepairTests
{
    private static string Task(string id, string file) =>
        $$"""{"id":"{{id}}","title":"Write {{file}}","objective":"Write {{file}}","executor":"first","dependencies":[],"affected_files":["{{file}}"]}""";

    [Fact]
    public async Task A_plan_one_task_over_the_budget_gets_a_repair_round_and_the_repaired_plan_runs()
    {
        using var box = new Sandbox("over-budget-plan");
        var prompts = new List<string>();
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            lock (prompts) prompts.Add(invocation.Label);
            if (invocation.Label == "planning")
                return new() { Outcome = RunOutcome.Ok, Text = $$"""{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{{Task("one", "a.txt")}},{{Task("two", "b.txt")}},{{Task("three", "c.txt")}}]}""" };
            if (invocation.Label == "plan repair")
                return new() { Outcome = RunOutcome.Ok, Text = $$"""{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{{Task("one", "a.txt")}},{{Task("two", "b.txt")}}]}""" };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = "{}" };
            var file = invocation.Prompt.Contains("Write b.txt", StringComparison.Ordinal) ? "b.txt" : "a.txt";
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, file), "written");
            return new() { Outcome = RunOutcome.Ok, Text = $$"""{"result":"Wrote {{file}}"}""" };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt and b.txt", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, Budget = new CollaborationBudget { MaximumTasks = 2 },
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost(ApprovalDecision.Allow));
        await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        var timeline = engine.Session.Timeline.Select(entry => entry.Text).ToList();
        Assert.Contains("plan repair", prompts);
        Assert.Contains(timeline, text => text.Contains("only 2 more fit this request's task budget of 2", StringComparison.Ordinal));
        Assert.DoesNotContain(timeline, text => text.Contains("internal error", StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(box.Project, "a.txt")));
        Assert.True(File.Exists(Path.Combine(box.Project, "b.txt")));
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
            { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.CodeReview };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            System.Threading.Tasks.Task.FromResult(reply(invocation));
    }
}
