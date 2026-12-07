using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 81: the local-model readiness check always looked at Ollama, so a team requiring another local model was Ready
/// whenever Ollama was enabled, and otherwise told the user to install Ollama. It now checks the agent the requirement names.
/// </summary>
public sealed class LocalModelRequirementTests
{
    [Fact]
    public void A_team_requiring_a_non_Ollama_local_model_reports_that_model_missing()
    {
        using var sandbox = new Sandbox("local-model-requirement");
        var core = sandbox.Core();
        var ollama = new FixtureAdapter(core.Platform, "ollama", "Ollama", AgentStatus.Supported);
        var other = new FixtureAdapter(core.Platform, "local-other", "Other local runtime", AgentStatus.NotInstalled);
        var registry = new AgentRegistry(core.Platform, [ollama, other]);
        registry.Detect("ollama");
        registry.Detect("local-other");
        var service = new JobTeamService(core.Platform, core.Skills, registry, () => ["ollama"]);
        JobTeam Requiring(string id) => new()
        {
            Id = "placeholder-local", Name = "Placeholder local team", Summary = "",
            Requirements = [new(RequirementKind.LocalModel, id, "A local model", RequirementLevel.Required, "Runs on this computer.")],
        };

        var missing = Assert.Single(service.Check(Requiring("local-other"), TimeSpan.MaxValue));
        Assert.Equal(RequirementState.NotInstalled, missing.State);
        Assert.Contains("Other local runtime", missing.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Ollama", missing.Detail, StringComparison.Ordinal);

        var ready = Assert.Single(service.Check(Requiring("ollama"), TimeSpan.MaxValue));
        Assert.Equal(RequirementState.Ready, ready.State);
    }

    private sealed class FixtureAdapter(IPlatformService platform, string id, string name, AgentStatus status) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => name;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = name, Status = status };
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "" });
    }
}
