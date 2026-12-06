using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 54: every queued task with optional_review was set to Skipped right after the plan, so the review the leader asked for
/// never ran and the request still reported COMPLETE. A planned optional review is now queued and runs.
/// </summary>
public sealed class OptionalReviewRunsTests
{
    private const string Write = """{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}""";
    private const string Review = """{"id":"review","title":"Review A","objective":"Review a.txt for mistakes","executor":"first","dependencies":["write"],"affected_files":[],"optional_review":true}""";

    private static async Task<(Session Session, List<string> Objectives)> RunAsync(Sandbox box, string tasks)
    {
        var objectives = new List<string>();
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = $$"""{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{{tasks}}]}""" };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = """{"goal_status":"COMPLETE","reason":"Done","verification":"a.txt exists","tasks":[]}""" };
            if (invocation.Prompt.Contains("Review a.txt for mistakes", StringComparison.Ordinal))
            {
                lock (objectives) objectives.Add("review");
                return new() { Outcome = RunOutcome.Ok, Text = """{"result":"No mistakes found in a.txt"}""" };
            }
            lock (objectives) objectives.Add("write");
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "a.txt"), "written");
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost(ApprovalDecision.Allow));
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));
        return (session, objectives);
    }

    [Fact]
    public async Task A_plan_with_an_optional_review_runs_that_review()
    {
        using var box = new Sandbox("optional-review-runs");
        var (session, objectives) = await RunAsync(box, Write + "," + Review);
        Assert.Equal(["write", "review"], objectives);
        var review = Assert.Single(session.Tasks, task => task.OptionalReview);
        Assert.Equal(TaskState.Done, review.State);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("Optional review not requested", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_plan_without_one_has_no_review_task()
    {
        using var box = new Sandbox("optional-review-none");
        var (session, objectives) = await RunAsync(box, Write);
        Assert.Equal(["write"], objectives);
        Assert.DoesNotContain(session.Tasks, task => task.OptionalReview);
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
