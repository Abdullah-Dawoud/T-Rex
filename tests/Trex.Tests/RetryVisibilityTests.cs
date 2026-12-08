using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order, waiting limits and engine events: a slow provider is retried a fixed number of times and the timeline says which try it is,
/// and a request that finished only part of its tasks names the task that is still open instead of reading as a full success.
/// </summary>
public sealed class RetryVisibilityTests
{
    [Fact]
    public async Task A_provider_without_capacity_is_retried_twice_and_each_retry_is_numbered()
    {
        using var box = new Sandbox("capacity-retry-visible");
        var adapter = new Adapter("first", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Failed, Reason = "The provider reported no capacity.",
            Failure = new(AgentAvailabilityState.TemporarilyUnavailable, "http_503"),
        }));
        var member = Member(adapter);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "What does the fixture say?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [member], Leader = member, AutomaticRecovery = true, MaxAutoFallbacks = 0,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        // The cap is the whole point: three calls, two of them retries, then the request stops instead of circling the provider.
        Assert.Equal(3, adapter.Calls);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("(retry 1 of 2)", StringComparison.Ordinal));
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("(retry 2 of 2)", StringComparison.Ordinal));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("(retry 3 of", StringComparison.Ordinal));
        Assert.False(SessionStatusText.IsSuccessful(session.Status));
    }

    [Fact]
    public async Task A_handoff_names_which_try_is_running()
    {
        using var box = new Sandbox("handoff-try-count");
        var first = new Adapter("first", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Unavailable, Reason = "Fixture unavailable", FallbackEligible = true,
        }));
        var second = new Adapter("second", box.Platform, invocation => Task.FromResult(invocation.Prompt.Contains("YOUR ASSIGNMENT:", StringComparison.Ordinal)
            ? Ok("{\"result\":\"Read completed\"}")
            : Ok("{\"goal_status\":\"COMPLETE\",\"reason\":\"Read finished\",\"tasks\":[]}")));
        var plans = 0;
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok(++plans == 1 ? """
            {"goal_status":"CONTINUE","reason":"One independent read","tasks":[
              {"id":"task-0001","title":"Read","objective":"Read the fixture","executor":"first","dependencies":[],"affected_files":[]}]}
            """ : """{"goal_status":"COMPLETE","reason":"Read finished","verification":"The fixture was read","tasks":[]}""")));
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Read the fixture and report what it says.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [Member(leader), Member(first), Member(second)], Leader = Member(leader),
            AutomaticRecovery = true, MaxAutoFallbacks = 1, MaxRounds = 3, MaxParallel = 1,
        }, new AgentRegistry(box.Platform, [leader, first, second]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(1, first.Calls);
        Assert.Equal(TaskState.Done, Assert.Single(session.Tasks).State);
        Assert.Contains(session.Messages, item => item.Text.Contains("takes over (try 2 of", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_that_finished_part_of_its_tasks_names_the_task_that_is_still_open()
    {
        using var box = new Sandbox("partial-names-open-task");
        var reader = new Adapter("reader", box.Platform, _ => Task.FromResult(Ok("{\"result\":\"Read completed\"}")));
        var broken = new Adapter("broken", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Failed, Reason = "Fixture failed", FallbackEligible = false,
        }));
        var plans = 0;
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok(++plans == 1 ? """
            {"goal_status":"CONTINUE","reason":"Two independent reads","tasks":[
              {"id":"task-0001","title":"Read A","objective":"Read the first fixture","executor":"reader","dependencies":[],"affected_files":[]},
              {"id":"task-0002","title":"Read B","objective":"Read the second fixture","executor":"broken","dependencies":[],"affected_files":[]}]}
            """ : """{"goal_status":"COMPLETE","reason":"Both reads are done","verification":"Both fixtures were read","tasks":[]}""")));
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Read two fixture sources and report both.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [Member(leader), Member(reader), Member(broken)], Leader = Member(leader),
            AutomaticRecovery = false, MaxAutoFallbacks = 0, MaxRounds = 2, MaxParallel = 2,
        }, new AgentRegistry(box.Platform, [leader, reader, broken]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        // The leader claims completion with one task failed. The result must not read as success, and it must name the open task.
        Assert.Equal(SessionStatus.Partial, session.Status);
        var outcome = Assert.IsType<Outcome>(session.Outcome);
        Assert.Contains("partly completed", outcome.Headline, StringComparison.Ordinal);
        Assert.Contains("#2 (", outcome.Headline, StringComparison.Ordinal);
        Assert.Contains("did not finish", outcome.Headline, StringComparison.Ordinal);
        Assert.Contains("#2 is ", outcome.Reason, StringComparison.Ordinal);
        Assert.False(outcome.ProductionReady);
    }

    private static TeamMember Member(Adapter adapter) => new(adapter, null, null, false, PrivacyKind.Local);
    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private sealed class Adapter(string id, IPlatformService platform, Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> run)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public Adapter(string id, IPlatformService platform, Func<AgentInvocation, Task<AgentRunResult>> run)
            : this(id, platform, (invocation, _) => run(invocation)) { }

        public int Calls;
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Local fixture";
        public override string Description => "No paid model";
        public override int MaxConcurrentRuns => 1;
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        protected override string[] CommandNames => [];
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Interlocked.Increment(ref Calls); return run(invocation, cancellationToken); }
    }
}
