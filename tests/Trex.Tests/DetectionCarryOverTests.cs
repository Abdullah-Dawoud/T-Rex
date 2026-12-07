using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 66: Detect copied the previous Supported status, version and reason whenever the program path was unchanged, so an
/// install broken in place kept reporting Supported until a health check ran. Supported now carries over only while the program is unchanged.
/// </summary>
public sealed class DetectionCarryOverTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-detect-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task An_unchanged_program_stays_Supported_and_one_changed_in_place_is_detected_afresh()
    {
        var program = Path.Combine(_root, "fixture-agent.exe");
        File.WriteAllText(program, "working build");
        var platform = PlatformFactory.Create(Path.Combine(_root, "home"));
        var adapter = new FixtureAdapter(platform, program);
        var registry = new AgentRegistry(platform, [adapter]);

        Assert.Equal(AgentStatus.Supported, (await registry.CheckHealthAsync(adapter.Id, CancellationToken.None)).Status);
        Assert.Equal(AgentStatus.Supported, registry.Detect(adapter.Id).Status);

        // Broken in place: same path, different file.
        File.WriteAllText(program, "half-written update");
        File.SetLastWriteTimeUtc(program, DateTime.UtcNow.AddMinutes(1));
        var fresh = registry.Detect(adapter.Id);
        Assert.Equal(AgentStatus.Available, fresh.Status);
        Assert.Equal("", fresh.Reason);
    }

    [Fact]
    public async Task A_changed_reported_version_is_detected_afresh()
    {
        var program = Path.Combine(_root, "fixture-agent.exe");
        File.WriteAllText(program, "working build");
        var platform = PlatformFactory.Create(Path.Combine(_root, "home"));
        var adapter = new FixtureAdapter(platform, program);
        var registry = new AgentRegistry(platform, [adapter]);
        await registry.CheckHealthAsync(adapter.Id, CancellationToken.None);

        adapter.Version = "2.0.0";
        Assert.Equal(AgentStatus.Available, registry.Detect(adapter.Id).Status);
    }

    private sealed class FixtureAdapter(IPlatformService platform, string program) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public string Version { get; set; } = "1.0.0";
        public override string Id => "fixture-detect";
        public override string Name => "Fixture detect";
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) =>
            new() { Id = Id, Name = Name, Status = AgentStatus.Available, Path = program, Version = Version };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) =>
            Task.FromResult(detection with { Status = AgentStatus.Supported, Reason = "Fixture check passed." });
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "" });
    }
}
