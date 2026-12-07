using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

// Work order item 126: the health check used the child environment while sign-in and runs used the agent environment.
public sealed class HealthCheckEnvironmentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-health-env-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [WindowsFact]
    public async Task An_agent_whose_cli_needs_its_config_variable_reports_ready()
    {
        var platform = PlatformFactory.Create(Path.Combine(_root, "home"));
        var adapter = new ConfigFolderAdapter(platform, Path.Combine(_root, "agent-config"));
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        var checkedDetection = await adapter.CheckHealthAsync(new() { Id = adapter.Id, Name = adapter.Name, Status = AgentStatus.Available, Path = powerShell }, CancellationToken.None);

        Assert.Equal(AgentStatus.Supported, checkedDetection.Status);
        Assert.Equal("4.5.6", checkedDetection.Version);
    }

    private sealed class ConfigFolderAdapter(IPlatformService platform, string configFolder) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => "fixture-config";
        public override string Name => "Fixture config";
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles };
        protected override string[] CommandNames => [];
        // Like CODEX_HOME or CLAUDE_CONFIG_DIR: the CLI fails without its config folder variable.
        protected override string[] VersionArguments =>
            ["-NoProfile", "-NonInteractive", "-Command", "if ($env:TREX_FIXTURE_CONFIG_DIR) { 'fixture 4.5.6' } else { [Console]::Error.WriteLine('no config folder'); exit 3 }"];
        public override IDictionary<string, string?> AgentEnvironment()
        {
            var environment = base.AgentEnvironment();
            environment["TREX_FIXTURE_CONFIG_DIR"] = configFolder;
            return environment;
        }
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "" });
    }
}
