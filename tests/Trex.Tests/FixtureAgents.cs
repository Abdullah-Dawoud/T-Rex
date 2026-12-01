using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>A scriptable agent for routing, fallback and selection tests. It never starts a process.</summary>
internal sealed class FixtureAdapter(IPlatformService platform, string id, IEnumerable<Capability>? capabilities = null, Func<AgentInvocation, AgentRunResult>? run = null)
    : CliAgentAdapter(new ProcessRunner(platform), platform)
{
    public int Calls { get; private set; }
    public List<AgentInvocation> Invocations { get; } = [];
    public override string Id => id;
    public override string Name => id;
    public override string Provider => "Fixture";
    public override string Description => "Scriptable fixture agent";
    public override IReadOnlySet<Capability> Capabilities { get; } = (capabilities ?? [Capability.ReadFiles, Capability.Planning, Capability.WriteFiles, Capability.CodeReview]).ToHashSet();
    protected override string[] CommandNames => [];
    public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
    public override AgentDetection Detect(IPlatformService service) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
    public override string DataDestination(string? model) => "Fixture";
    public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
    public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        Calls++;
        lock (Invocations) Invocations.Add(invocation);
        return Task.FromResult(run?.Invoke(invocation) ?? new AgentRunResult { Outcome = RunOutcome.Ok, Text = "{}" });
    }

    public static TeamMember Member(IPlatformService platform, string id, bool canWrite = false, IEnumerable<Capability>? capabilities = null, Func<AgentInvocation, AgentRunResult>? run = null) =>
        new(new FixtureAdapter(platform, id, capabilities, run), "fixture", null, canWrite, PrivacyKind.Local);
}
