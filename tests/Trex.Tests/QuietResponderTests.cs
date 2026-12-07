using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 90: a question or plan answered by another agent than the Leader wrote "took over as Leader after X failed" although
/// nothing failed, and rewrote the session's Leader. The responder is now picked quietly.
/// </summary>
public sealed class QuietResponderTests
{
    [Fact]
    public async Task A_question_answered_by_a_non_leader_writes_no_failure_line()
    {
        using var box = new Sandbox("quiet-responder");
        var lead = new FixtureAdapter("lead-agent", box.Platform);
        var helper = new FixtureAdapter("helper-agent", box.Platform);
        var registry = new AgentRegistry(box.Platform, [lead, helper]);
        await registry.CheckHealthAsync(lead.Id, default);
        await registry.CheckHealthAsync(helper.Id, default);
        // The leader may not read project files for this request, so the question goes to the helper.
        var leader = new TeamMember(lead, null, null, false, PrivacyKind.Local) { ProjectReadsAllowed = false };
        var other = new TeamMember(helper, null, null, false, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "What does the fixture say?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture read-only"),
            Members = [leader, other], Leader = leader,
        }, registry, new ScriptedHost(ApprovalDecision.Deny), new SessionStore(box.Platform.Paths.Sessions));

        var session = await engine.RunAsync(default);

        Assert.Single(helper.Calls);
        Assert.DoesNotContain(session.Timeline, item => item.Kind == TimelineKind.Fallback || item.Text.Contains("failed", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("lead-agent", session.Leader);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Calls { get; } = [];
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Planning, Capability.ReadFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Available, Path = "fixture" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) =>
            Task.FromResult(detection with { Status = AgentStatus.Supported });
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Calls.Add(invocation); return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "answer" }); }
    }
}
