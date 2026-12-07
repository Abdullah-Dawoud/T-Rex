using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

// Work order item 115: one adapter that threw ended the whole discovery scan before its result was saved.
public sealed class DiscoveryAdapterFailureTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-discovery-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task An_adapter_that_throws_is_reported_broken_and_the_others_are_still_scanned_and_saved()
    {
        var program = Path.Combine(_root, "fixture-agent.exe");
        File.WriteAllText(program, "build");
        var platform = PlatformFactory.Create(Path.Combine(_root, "home"));
        var good = new FixtureAdapter(platform, program, "fixture-good", throwOnDetect: false);
        var bad = new FixtureAdapter(platform, program, "fixture-bad", throwOnDetect: true);
        var discovery = new Discovery(platform, new AgentRegistry(platform, [bad, good]));

        var result = await discovery.FullScanAsync(null, CancellationToken.None);

        Assert.Equal(AgentStatus.Supported, Assert.Single(result.Items, item => item.Id == "fixture-good").Status);
        var broken = Assert.Single(result.Items, item => item.Id == "fixture-bad");
        Assert.Equal(AgentStatus.Broken, broken.Status);
        Assert.Contains("could not be checked", broken.Detail);
        Assert.Contains(discovery.LoadCached()!.Items, item => item.Id == "fixture-good" && item.Status == AgentStatus.Supported);
    }

    private sealed class FixtureAdapter(IPlatformService platform, string program, string id, bool throwOnDetect) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) => throwOnDetect
            ? throw new InvalidOperationException("Fixture detection failure.")
            : new() { Id = Id, Name = Name, Status = AgentStatus.Available, Path = program, Version = "1.0.0" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) =>
            Task.FromResult(detection with { Status = AgentStatus.Supported, Reason = "Fixture check passed." });
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "" });
    }
}
