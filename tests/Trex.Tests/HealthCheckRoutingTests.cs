using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 67: an agent whose own health check says AuthRequired or Broken is unhealthy, the check registers that result,
/// and a request does not dispatch to it.
/// </summary>
public sealed class HealthCheckRoutingTests
{
    [Theory]
    [InlineData(AgentStatus.AuthRequired, true)]
    [InlineData(AgentStatus.Broken, false)]
    public async Task A_failed_health_check_makes_the_agent_unhealthy(AgentStatus status, bool signIn)
    {
        using var box = new Sandbox("health-check-routing");
        var adapter = new CheckedAdapter("checked", box.Platform, status);
        var registry = new AgentRegistry(box.Platform, [adapter]);

        var detection = await registry.CheckHealthAsync(adapter.Id, default);

        Assert.Equal(status, detection.Status);
        var health = registry.Health(adapter.Id);
        Assert.False(health.Healthy);
        Assert.Equal(signIn, health.RequiresSignIn);
        Assert.Contains("fixture check", health.Reason);
        Assert.True(registry.RecentlyFailed(adapter.Id));

        registry.ResetHealth(adapter.Id);
        Assert.True(registry.Health(adapter.Id).Healthy);
    }

    [Fact]
    public async Task A_signed_out_agent_is_not_dispatched_and_the_reason_is_shown()
    {
        using var box = new Sandbox("health-check-dispatch");
        var adapter = new CheckedAdapter("signed-out", box.Platform, AgentStatus.AuthRequired);
        var registry = new AgentRegistry(box.Platform, [adapter]);
        await registry.CheckHealthAsync(adapter.Id, default);
        var member = new TeamMember(adapter, null, null, false, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "What does the fixture say?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture read-only"),
            Members = [member], Leader = member,
        }, registry, new ScriptedHost(ApprovalDecision.Deny), new SessionStore(box.Platform.Paths.Sessions));

        var session = await engine.RunAsync(default);

        Assert.Empty(adapter.Calls);
        Assert.Contains(session.Timeline, item => item.Text.Contains("fixture check", StringComparison.Ordinal));
    }

    private sealed class CheckedAdapter(string id, IPlatformService platform, AgentStatus checkedStatus)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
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
            Task.FromResult(detection with { Status = checkedStatus, Reason = $"{id} fixture check: {checkedStatus}" });
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Calls.Add(invocation); return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "answer" }); }
    }
}
