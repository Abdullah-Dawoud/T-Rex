using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Release audit (dead ends): a request can end in a state that is not a failure of the work and still leave the person with nothing to
/// press. A stop and a review that did not pass are both endings like that, and both must offer a next step.
/// </summary>
public sealed class DeadEndRecoveryTests
{
    [Fact]
    public async Task A_request_the_person_stopped_offers_a_next_step()
    {
        using var box = new Sandbox("stopped-next-step");
        using var cancel = new CancellationTokenSource();
        var adapter = new FixtureAdapter("first", box.Platform, async (_, _, token) =>
        {
            cancel.Cancel(); // the person presses stop while the agent is working
            await Task.Delay(Timeout.Infinite, token);
            return new() { Outcome = RunOutcome.Ok, Text = "{}" };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Do the thing.", Members = [leader], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost(ApprovalDecision.Allow));
        var session = await engine.RunAsync(cancel.Token).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.NotEmpty(session.Outcome!.Recovery);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<FixtureAdapter, AgentInvocation, CancellationToken, Task<AgentRunResult>> reply)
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
            reply(this, invocation, cancellationToken);
    }
}
