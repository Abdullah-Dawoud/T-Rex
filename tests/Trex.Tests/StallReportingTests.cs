using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Review item 1, the stall path's own reporting. A stalled call says what happened and what is kept; it does not promise an attempt that
/// T-Rex may never make. A stall shorter than a minute is not reported as "0 minutes", and a request whose only call the stall guard stopped
/// did start, so it is not reported as one that could not start.
/// </summary>
public sealed class StallReportingTests
{
    private static async Task<(Session Session, List<AgentInvocation> Calls)> RunStalledQuestion(Sandbox box)
    {
        var calls = new List<AgentInvocation>();
        var adapter = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        }, calls);
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "What does the fixture say?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [member], Leader = member, AutomaticRecovery = true, StallLimit = TimeSpan.FromSeconds(1), DeliveryStallLimit = TimeSpan.FromSeconds(3),
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        return (session, calls);
    }

    [Fact]
    public async Task A_stalled_call_does_not_promise_an_attempt_that_never_comes()
    {
        using var box = new Sandbox("stall-no-promise");
        var (session, calls) = await RunStalledQuestion(box);

        // One agent, nothing reported: no retry and no agent to take over, so no second attempt is made.
        Assert.Single(calls);
        var run = Assert.Single(session.Runs);
        Assert.Equal("stalled", run.HostTermination);
        Assert.DoesNotContain("next attempt", run.Reason, StringComparison.Ordinal);
        Assert.Contains("Files already written are kept", run.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("next attempt", session.Outcome!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stall_shorter_than_a_minute_is_reported_in_seconds()
    {
        using var box = new Sandbox("stall-seconds");
        var (session, _) = await RunStalledQuestion(box);

        var run = Assert.Single(session.Runs);
        Assert.Contains("went silent for ", run.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("0 minutes", run.Reason, StringComparison.Ordinal);
        Assert.Matches(@"went silent for \d+s", run.Reason);
        var stalled = Assert.Single(session.Events, item => item.NativeType == "provider_stalled");
        Assert.DoesNotContain("0 minutes", stalled.Detail);
        Assert.Matches(@"reported nothing for \d+s", stalled.Detail);
    }

    [Fact]
    public async Task A_request_stopped_by_the_stall_guard_says_it_could_not_be_completed()
    {
        using var box = new Sandbox("stall-status");
        var (session, _) = await RunStalledQuestion(box);

        // The agent did start: it ran until the guard stopped it, so the request did not fail to start.
        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.Equal("Request could not be completed.", session.Outcome!.Headline);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> reply, List<AgentInvocation> calls)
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
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { lock (calls) calls.Add(invocation); return reply(invocation, cancellationToken); }
    }
}
