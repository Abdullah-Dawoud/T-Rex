using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 22: a switch turned off during a run reaches the next connected-tool call. The per-call check reads the user's live
/// switches (with the request's own narrowing and live Full Access), and it checks every capability the call can use, not only MCP tools.
/// </summary>
public sealed class LiveToolPermissionTests
{
    private static McpServerSpec Local(string name) => new(name, "npx", ["-y", name], new Dictionary<string, string>());
    private static McpServerSpec Remote(string name) => new(name, "", [], new Dictionary<string, string>(), Url: "https://example.invalid/mcp");

    [Fact]
    public void Each_switch_the_call_can_use_is_checked()
    {
        var on = new PermissionSettings { McpTools = true, Browser = true, ComputerControl = true, Network = true };
        McpServerSpec[] connected = [Local("browser"), Local("computer"), Remote("remote"), Local("plain")];
        string? Refusal(string server, PermissionSettings now) =>
            RequestEngine.ConnectedToolCallRefusal(server, connected, ["browser"], ["computer"], on, now);

        foreach (var server in new[] { "browser", "computer", "remote", "plain" }) Assert.Null(Refusal(server, on));
        Assert.Equal("Connected tools are turned off", Refusal("plain", new() { McpTools = false, Browser = true, ComputerControl = true, Network = true }));
        Assert.Equal("Browser is turned off", Refusal("browser", new() { McpTools = true, Browser = false, ComputerControl = true, Network = true }));
        Assert.Equal("Computer control is turned off", Refusal("computer", new() { McpTools = true, Browser = true, ComputerControl = false, Network = true }));
        Assert.Equal("Network is turned off", Refusal("remote", new() { McpTools = true, Browser = true, ComputerControl = true, Network = false }));
        // A local server does not use the network, and T-Rex's own servers are not connected tools.
        Assert.Null(Refusal("plain", new() { McpTools = true, Network = false }));
        Assert.Null(Refusal("trex_control", new() { McpTools = false }));
        // Network off when the request started is how the request has run all along; only turning it off during the run refuses.
        var startedOff = new PermissionSettings { McpTools = true, Network = false };
        Assert.Null(RequestEngine.ConnectedToolCallRefusal("remote", connected, [], [], startedOff, startedOff));
    }

    [Fact]
    public void The_request_s_live_permissions_follow_the_switches_and_a_revoked_Full_Access()
    {
        using var box = new Sandbox("live-permissions");
        var core = box.Core();
        core.Settings.Permissions.McpTools = false;
        core.Settings.Permissions.Network = false;
        var granted = true;
        var engine = core.CreateRequest(box.Project, "Summarize the notes", new ScriptedHost(),
            [new(new OllamaAdapter(() => "fixture"), "fixture", null, false, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [],
            nativeWorkspaceAutonomy: () => granted);
        var live = engine.Options.LivePermissions!;
        // Full Access turns MCP tools and Network on for the request.
        Assert.True(live().McpTools);
        Assert.True(live().Network);
        // Revoking it during the run falls back to the user's own switches at the next call.
        granted = false;
        Assert.False(live().McpTools);
        Assert.False(live().Network);
        core.Settings.Permissions.McpTools = true;
        Assert.True(live().McpTools);
        core.Settings.Permissions.McpTools = false;
        Assert.False(live().McpTools);
    }

    [Fact]
    public void A_local_first_request_stays_local_at_every_call()
    {
        using var box = new Sandbox("live-permissions-local");
        var core = box.Core();
        core.Settings.Permissions.Network = true;
        var profile = new ProjectProfile { Path = box.Project, Department = "local-private" };
        var engine = core.CreateRequest(box.Project, "Summarize the notes", new ScriptedHost(),
            [new(new OllamaAdapter(() => "fixture"), "fixture", null, false, PrivacyKind.Local)], profile, [], []);
        Assert.False(engine.Options.LivePermissions!().Network);
        Assert.False(engine.Options.LivePermissions!().Browser);
    }

    [Fact]
    public async Task A_call_after_MCP_tools_is_turned_off_is_refused_and_the_timeline_says_why()
    {
        using var box = new Sandbox("live-permissions-engine");
        var live = new PermissionSettings { McpTools = true, Network = true };
        var refused = new List<bool>();
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.ValidateMcpCall is { } validate && refused.Count == 0)
            {
                refused.Add(validate("connected", "send"));
                // The user turns MCP tools off while the request is running.
                live.McpTools = false;
                refused.Add(validate("connected", "send"));
            }
            return new() { Outcome = RunOutcome.Ok, Text = "Done." };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Say hello", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, McpServers = [Local("connected")],
            Permissions = new PermissionSettings { McpTools = true, Network = true }, LivePermissions = () => live,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Equal([true, false], refused);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Warning
            && entry.Text.Contains("A call to the connected tool connected was refused: Connected tools are turned off in Permissions.", StringComparison.Ordinal));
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
