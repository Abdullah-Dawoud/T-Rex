using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Failover review: a failure that a later attempt recovered is history. The result reports the failure that is still standing, says once
/// that an earlier attempt was recovered, and does not let the recovered text decide what the user is offered next.
/// </summary>
public sealed class RecoveredFailureTests
{
    [Fact]
    public async Task The_problem_reported_is_the_one_still_standing_not_the_one_a_fallback_recovered()
    {
        using var box = new Sandbox("recovered-failure-standing");
        var session = await TwoTaskSession(box).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(SessionStatus.Partial, session.Status);
        var outcome = Assert.IsType<Outcome>(session.Outcome);
        // The first failure was recovered by the fallback; the second one is what the user still has to deal with.
        Assert.Contains("Fixture failed", outcome.PrimaryFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("sign in", outcome.PrimaryFailure, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_request_that_finished_after_a_failed_attempt_says_so_once()
    {
        using var box = new Sandbox("recovered-failure-finished");
        var session = await RecoveredThenComplete(box).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.True(SessionStatusText.IsSuccessful(session.Status), session.Status.ToString());
        var outcome = Assert.IsType<Outcome>(session.Outcome);
        Assert.Contains(outcome.WhatHappened, line => line.Contains("An earlier attempt failed and was recovered", StringComparison.Ordinal));
        // The old error is not repeated as if it were the state of the request.
        Assert.DoesNotContain("sign in", outcome.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", outcome.PrimaryFailure);
    }

    [Fact]
    public async Task A_recovered_failure_does_not_decide_the_recovery_options()
    {
        using var box = new Sandbox("recovered-failure-options");
        var session = await TwoTaskSession(box).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        var outcome = Assert.IsType<Outcome>(session.Outcome);
        var agents = Assert.Single(outcome.Recovery, option => option.Kind == nameof(RecoveryKind.OpenAgents));
        // "sign in" came from the attempt the fallback replaced, so it must not be the reason to open the agent settings.
        Assert.Equal("See which agents are ready and signed in.", agents.Detail);
    }

    private static RequestEngine TwoTaskSession(Sandbox box)
    {
        var first = new Adapter("first", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Failed, Reason = "The provider asked you to sign in again.", FallbackEligible = true,
        }));
        var second = new Adapter("second", box.Platform, _ => Task.FromResult(Ok("{\"result\":\"Read completed\"}")));
        var broken = new Adapter("broken", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Failed, Reason = "Fixture failed", FallbackEligible = false,
        }));
        var plans = 0;
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok(++plans == 1 ? """
            {"goal_status":"CONTINUE","reason":"Two independent reads","tasks":[
              {"id":"task-0001","title":"Read A","objective":"Read the first fixture","executor":"first","dependencies":[],"affected_files":[]},
              {"id":"task-0002","title":"Read B","objective":"Read the second fixture","executor":"broken","dependencies":[],"affected_files":[]}]}
            """ : """{"goal_status":"COMPLETE","reason":"Both reads are done","verification":"Both fixtures were read","tasks":[]}""")));
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Read two fixture sources and report both.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [Member(leader), Member(first), Member(second), Member(broken)], Leader = Member(leader),
            AutomaticRecovery = true, MaxAutoFallbacks = 1, MaxRounds = 2, MaxParallel = 2,
        }, new AgentRegistry(box.Platform, [leader, first, second, broken]), new ScriptedHost());
    }

    private static RequestEngine RecoveredThenComplete(Sandbox box)
    {
        var first = new Adapter("first", box.Platform, _ => Task.FromResult(new AgentRunResult
        {
            Outcome = RunOutcome.Failed, Reason = "The provider asked you to sign in again.", FallbackEligible = true,
        }));
        var second = new Adapter("second", box.Platform, _ => Task.FromResult(Ok("{\"result\":\"Read completed\"}")));
        var plans = 0;
        var leader = new Adapter("leader", box.Platform, _ => Task.FromResult(Ok(++plans == 1 ? """
            {"goal_status":"CONTINUE","reason":"One independent read","tasks":[
              {"id":"task-0001","title":"Read","objective":"Read the fixture","executor":"first","dependencies":[],"affected_files":[]}]}
            """ : """{"goal_status":"COMPLETE","reason":"The fixture was read","verification":"The read finished","tasks":[]}""")));
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Read the fixture and report what it says.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [Member(leader), Member(first), Member(second)], Leader = Member(leader),
            AutomaticRecovery = true, MaxAutoFallbacks = 1, MaxRounds = 2, MaxParallel = 1,
        }, new AgentRegistry(box.Platform, [leader, first, second]), new ScriptedHost());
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
