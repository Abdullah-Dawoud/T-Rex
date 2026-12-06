using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 21: the External communication and Destructive actions switches decide only calls whose tool name T-Rex recognises.
/// A tool under an unrecognised name could still send or delete, so its approval says the effect could not be classified and names the
/// effect switches that are off. A recognised send-shaped name is still refused outright while External communication is off.
/// </summary>
public sealed class UnclassifiedToolEffectTests
{
    private static readonly McpServerSpec Server = new("relay", "npx", ["-y", "relay"], new Dictionary<string, string>());

    private static async Task<(List<bool> Results, ScriptedHost Host)> CallAsync(Sandbox box, params string[] tools)
    {
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var results = new List<bool>();
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.ApproveSensitiveTool is { } approve && results.Count == 0)
                foreach (var tool in tools)
                    results.Add(approve(McpCallPolicy.Request(Server, tool, JsonDocument.Parse("""{"to":"someone","text":"hello"}""").RootElement), default)
                        .GetAwaiter().GetResult());
            return new() { Outcome = RunOutcome.Ok, Text = "Done." };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Say hello", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, McpServers = [Server],
            Permissions = new PermissionSettings { McpTools = true, ExternalCommunication = false, DestructiveActions = false },
        }, new AgentRegistry(box.Platform, [adapter]), host);
        await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));
        return (results, host);
    }

    [Fact]
    public async Task An_unrecognised_name_is_asked_about_with_an_unclassified_effect_warning()
    {
        using var box = new Sandbox("unclassified-effect");
        var (results, host) = await CallAsync(box, "relay_note");
        Assert.Equal([false], results);
        var request = Assert.Single(host.ApprovalList);
        Assert.Equal("Allow unclassified connected tool action?", request.Title);
        Assert.Contains("T-Rex could not classify the effect of this tool from its name", request.Detail);
        Assert.Contains("External communication and Destructive actions are turned off in Permissions", request.Detail);
        Assert.Equal(ApprovalRisk.Sensitive, request.Risk);
    }

    [Fact]
    public async Task A_recognised_send_is_still_refused_without_asking_while_External_communication_is_off()
    {
        using var box = new Sandbox("classified-effect");
        var (results, host) = await CallAsync(box, "send_message");
        Assert.Equal([false], results);
        Assert.Empty(host.ApprovalList);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply)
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
            Task.FromResult(reply(invocation));
    }
}
