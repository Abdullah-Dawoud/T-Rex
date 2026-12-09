using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

public sealed class TrexRecoveryConcurrencyTests
{
    [Theory]
    [InlineData(RoutingPreset.Balanced)]
    public async Task Two_equal_share_tasks_overlap_on_distinct_agents_even_if_planner_names_one(RoutingPreset route)
    {
        using var box = new Sandbox("equal-share");
        var entered = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string plan = """
            {"goal_status":"CONTINUE","reason":"Independent deliverables","tasks":[
              {"id":"one","objective":"Summarize one file","executor":"first","dependencies":[],"affected_files":[]},
              {"id":"two","objective":"Summarize another file","executor":"first","dependencies":[],"affected_files":[]}]}
            """;
        const string done = """{"goal_status":"COMPLETE","reason":"Both summaries produced","tasks":[]}""";
        async Task<AgentRunResult> Run(AgentInvocation invocation)
        {
            if (!invocation.Prompt.Contains("YOUR ASSIGNMENT:")) return Ok(Volatile.Read(ref entered) == 0 ? plan : done);
            Assert.False(invocation.AllowCommands);
            if (Interlocked.Increment(ref entered) == 2) bothStarted.TrySetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return Ok("{\"result\":\"Summary produced\"}");
        }
        var first = new Adapter("first", box.Platform, Run, commands: true);
        var second = new Adapter("second", box.Platform, Run, commands: true);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Summarize two unrelated documents separately. Shares: first: 50%, second: 50%.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"), Members = [Member(first), Member(second)], Leader = Member(first),
            Routing = route,
            MaxParallel = 2, MaxRounds = 2, AllowCommands = true,
        }, new AgentRegistry(box.Platform, [first, second]), new ScriptedHost());
        using var timeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var session = await engine.RunAsync(timeLimit.Token);
        Assert.Equal(2, entered);
        Assert.Equal(["first", "second"], session.Tasks.Select(task => task.Agent));
        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
    }
    [Fact]
    public async Task Cancellation_during_agent_health_check_persists_one_terminal_outcome()
    {
        using var box = new Sandbox("cancel-startup");
        using var cancellation = new CancellationTokenSource();
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new Adapter("fixture", box.Platform, _ => throw new InvalidOperationException("No invocation expected"),
            checkHealth: async token =>
            {
                checking.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            });
        var registry = new AgentRegistry(box.Platform, [adapter]);
        registry.RegisterResult(adapter.Id, false, "Health check required", immediate: true);
        var member = Member(adapter);
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Inspect the fixture", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [member], Leader = member,
        }, registry, new ScriptedHost(), store);
        var request = engine.RunAsync(cancellation.Token);
        await checking.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();

        var result = await request.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SessionStatus.Cancelled, result.Status);
        Assert.Equal(0, adapter.Calls);
        var saved = Assert.IsType<Session>(store.Load(result.Id));
        Assert.Equal(SessionStatus.Cancelled, saved.Status);
        Assert.NotNull(saved.CompletedAt);
        Assert.NotNull(saved.Outcome);
        var completion = Assert.Single(saved.Events, item => item.Kind == RuntimeEventKind.TaskCompleted);
        Assert.Equal("Cancelled", completion.State);
    }

    [Fact]
    public async Task Scheduler_failure_cancels_and_drains_a_running_sibling_before_completion()
    {
        using var box = new Sandbox("scheduler-failure");
        var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Adapter("reader", box.Platform, async (_, token) =>
        {
            readerStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            return Ok("Read completed");
        });
        var writer = new Adapter("writer", box.Platform, _ => throw new InvalidOperationException("No invocation expected"));
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok("""
            {"goal_status":"CONTINUE","reason":"Independent tasks","tasks":[
              {"id":"read","objective":"Summarize existing source","executor":"reader","dependencies":[],"affected_files":[]},
              {"id":"write","objective":"Create the report","executor":"writer","dependencies":[],"affected_files":["report.md"]}]}
            """)));
        var planner = Member(leader);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Summarize existing source and create a report.",
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            Members = [planner, Member(reader), Member(writer) with { CanWrite = true }], Leader = planner,
            // Ask every time means the file-changes question is asked (TrexCore.cs derives ask-before-writes from the mode: AskEveryTime => true),
            // and since 8eaab26b06 the card after the file-changes card asks only what is new, so a write task whose writes are already allowed
            // raises no card at all. This fixture used AskBeforeWrites = false with Ask every time, a pair the app never builds, so the approval it
            // holds open was never asked for and the test waited for a question that does not exist.
            AskBeforeWrites = true, AllowCommands = false, ApprovalMode = ApprovalMode.AskEveryTime, MaxParallel = 2,
        }, new AgentRegistry(box.Platform, [leader, reader, writer]), new FailingApprovalHost(readerStarted.Task));

        var result = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, writer.Calls);
        Assert.Equal(SessionStatus.Failed, result.Status);
        var read = Assert.Single(result.Dispatches, item => item.AgentId == reader.Id);
        Assert.Equal("Terminal", read.State);
        Assert.Equal("Cancelled", read.Outcome);
        Assert.True(read.EndedAt <= result.CompletedAt);
    }

    [Fact]
    public async Task A_running_task_is_finalized_while_another_task_waits_for_approval()
    {
        using var box = new Sandbox("scheduler-approval");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var host = new HeldApprovalHost();
        var readerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Adapter("reader", box.Platform, async (_, token) =>
        {
            await host.Waiting.Task.WaitAsync(token);
            return Ok("{\"result\":\"Read complete\"}");
        });
        var writer = new Adapter("writer", box.Platform, _ => throw new InvalidOperationException("The write is denied."));
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok("""
            {"goal_status":"CONTINUE","reason":"Independent tasks","tasks":[
              {"id":"read","objective":"Summarize existing source","executor":"reader","dependencies":[],"affected_files":[]},
              {"id":"write","objective":"Create a report","executor":"writer","dependencies":[],"affected_files":["report.md"]}]}
            """)));
        var planner = Member(leader);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Summarize source and create a report.",
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            Members = [planner, Member(reader), Member(writer) with { CanWrite = true }], Leader = planner,
            // Ask every time means the file-changes question is asked (TrexCore.cs derives ask-before-writes from the mode: AskEveryTime => true),
            // and since 8eaab26b06 the card after the file-changes card asks only what is new, so a write task whose writes are already allowed
            // raises no card at all. This fixture used AskBeforeWrites = false with Ask every time, a pair the app never builds, so the approval it
            // holds open was never asked for and the test waited for a question that does not exist.
            AskBeforeWrites = true, AllowCommands = false, ApprovalMode = ApprovalMode.AskEveryTime, MaxParallel = 2, MaxRounds = 1,
        }, new AgentRegistry(box.Platform, [leader, reader, writer]), host);
        engine.TaskChanged += task => { if (task.Agent == reader.Id && task.State == TaskState.Done) readerDone.TrySetResult(); };
        var request = engine.RunAsync(stop.Token);
        try
        {
            await readerDone.Task.WaitAsync(TimeSpan.FromSeconds(5), stop.Token);
            Assert.False(host.Decision.Task.IsCompleted);
        }
        finally { host.Decision.TrySetResult(ApprovalDecision.Deny); }
        var result = await request.WaitAsync(stop.Token);
        Assert.Equal(0, writer.Calls);
        Assert.Contains(result.Events, item => item.NativeType == "scheduler_wait" && item.Title == "Waiting for workspace write approval" && item.Agent == "You");
        Assert.Contains(result.Events, item => item.NativeType == "scheduler_wait" && item.State == "Resolved" && item.Detail == "Waiting for workspace write approval" && item.Seconds >= 0);
    }

    private sealed class HeldApprovalHost : IEngineHost
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ApprovalDecision> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            Waiting.TrySetResult();
            return Decision.Task.WaitAsync(cancellationToken);
        }

        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task Read_only_file_permission_does_not_authorize_replay_after_external_tool_dispatch()
    {
        using var box = new Sandbox("tool-recovery");
        var first = new Adapter("first", box.Platform, call =>
        {
            call.OnActivity?.Invoke(new(ActivityKind.ToolStarted, "approved-server/update_record") { Source = RuntimeEventSource.Trex });
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "Disconnected after approved external operation", FallbackEligible = true });
        });
        var next = new Adapter("next", box.Platform, _ => Task.FromResult(Ok("Must not execute twice")));
        var a = Member(first); var b = Member(next);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "What happened?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [a, b], Leader = a }, new AgentRegistry(box.Platform, [first, next]), new ScriptedHost());
        var session = await engine.RunAsync(default);
        Assert.Equal(0, next.Calls);
        Assert.True(Assert.Single(session.RecoveryCheckpoints).WriteInspectionRequired);
        Assert.Contains(session.Events, item => item.Title == "Recovery blocked: inspect uncertain writes");
    }

    [Fact]
    public async Task Two_failed_tasks_share_one_fallback_without_exceeding_its_native_concurrency()
    {
        using var box = new Sandbox("concurrent-recovery");
        var active = 0; var maximum = 0; var plans = 0;
        var next = new Adapter("next", box.Platform, async _ =>
        {
            var count = Interlocked.Increment(ref active);
            maximum = Math.Max(maximum, count);
            try { await Task.Delay(100); return Ok("{\"result\":\"Inspected current fixture source; no changes\"}"); }
            finally { Interlocked.Decrement(ref active); }
        });
        var failedA = new Adapter("failed-a", box.Platform, _ => Task.FromResult(Fail()));
        var failedB = new Adapter("failed-b", box.Platform, _ => Task.FromResult(Fail()));
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok(++plans == 1
            ? """{"goal_status":"CONTINUE","reason":"Independent reads","tasks":[{"id":"a","title":"Read A","objective":"Read a fixture","executor":"failed-a","affected_files":[],"dependencies":[]},{"id":"b","title":"Read B","objective":"Read another fixture","executor":"failed-b","affected_files":[],"dependencies":[]}]}"""
            : """{"goal_status":"COMPLETE","reason":"Both inspected","verification":"No writes; fixture results retained","tasks":[]}""")));
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Inspect two fixture sources", Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [Member(next), Member(failedA), Member(failedB), Member(leader)], Leader = Member(leader), AllowCommands = false, MaxParallel = 3, MaxRounds = 2 },
            new AgentRegistry(box.Platform, [next, failedA, failedB, leader]), new ScriptedHost());
        var session = await engine.RunAsync(default);
        Assert.Equal(2, next.Calls);
        Assert.Equal(1, maximum);
        Assert.Equal(2, session.Tasks.Count);
        Assert.All(session.Tasks, item => Assert.Equal(TaskState.Done, item.State));
        Assert.All(session.RecoveryCheckpoints, item => Assert.False(item.WriteInspectionRequired));
    }

    private static TeamMember Member(Adapter adapter) => new(adapter, null, null, false, PrivacyKind.Local);
    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };
    private static AgentRunResult Fail() => new() { Outcome = RunOutcome.Unavailable, Reason = "Fixture unavailable", FallbackEligible = true };
    private sealed class FailingApprovalHost(Task readerStarted) : IEngineHost
    {
        public async Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken token)
        {
            await readerStarted.WaitAsync(TimeSpan.FromSeconds(5), token);
            throw new InvalidOperationException("Approval UI stopped");
        }

        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken token) => Task.FromResult<string?>(null);
    }

    private sealed class Adapter(string id, IPlatformService platform, Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> run,
        bool commands = false, Func<CancellationToken, Task>? checkHealth = null)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public Adapter(string id, IPlatformService platform, Func<AgentInvocation, Task<AgentRunResult>> run, bool commands = false,
            Func<CancellationToken, Task>? checkHealth = null)
            : this(id, platform, (invocation, _) => run(invocation), commands, checkHealth) { }

        public int Calls;
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Local fixture";
        public override string Description => "No paid model";
        public override int MaxConcurrentRuns => 1;
        public override IReadOnlySet<Capability> Capabilities { get; } = commands
            ? new HashSet<Capability> { Capability.ReadFiles, Capability.Planning, Capability.RunCommands }
            : new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        protected override string[] CommandNames => [];
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = checkHealth is null ? AgentStatus.Supported : AgentStatus.Available };
        public override async Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken token)
        {
            if (checkHealth is not null) await checkHealth(token);
            return detection with { Status = AgentStatus.Supported };
        }
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Interlocked.Increment(ref Calls); return run(invocation, cancellationToken); }
    }
}
