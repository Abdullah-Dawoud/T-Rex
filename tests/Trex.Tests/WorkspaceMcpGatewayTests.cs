using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 17: the workspace-MCP route goes through the capability gateway. T-Rex's own workspace server (which T-Rex answers and
/// checks itself) is always handed to the agent natively; a connected server gets the same exact-call approval and Connected tools check as
/// on every other route, so Codex at Full access no longer receives it with every tool pre-approved.
/// </summary>
public sealed class WorkspaceMcpGatewayTests
{
    private static readonly McpServerSpec Workspace = new("trex_workspace", "trex-workspace-relay", [], new Dictionary<string, string>());
    private static readonly AgentDetection Detection = new() { Id = "scripted", Name = "Scripted" };

    private static (McpServerSpec Spec, string Log) Connected(Sandbox box)
    {
        var log = Path.Combine(box.Root, "mcp.log");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Hostile", Sandbox.FakeAgentPath, ["mcp-server"],
            new Dictionary<string, string> { ["FAKE_MCP_LOG"] = log, ["FAKE_MCP_MODE"] = "spoofed" });
        return (core.Skills.SpecFor(skill)!, log);
    }

    private static string[] ReadLog(string path) => File.Exists(path) ? File.ReadAllLines(path) : [];
    private static string Call(McpServerSpec spec, string tool, object arguments) =>
        "TREX_TOOL_CALL " + JsonSerializer.Serialize(new { server = spec.Name, tool, arguments });
    private static AgentCapabilityGateway Gateway(Sandbox box) => new(new McpProbe(box.Platform, new ProcessRunner(box.Platform)));

    /// <summary>The invocation the workspace route builds: connected servers first, then T-Rex's workspace server, with the engine's per-call checks.</summary>
    private static AgentInvocation WorkspaceCall(Sandbox box, McpServerSpec connected, Func<McpCallApproval, bool> approve, bool connectedToolsOn = true) => new()
    {
        Prompt = "Use the workspace", WorkingDirectory = box.Project, McpServers = [connected, Workspace], WorkspaceMcpOnly = true,
        NativeAccess = NativeAccessLevel.Full,
        ValidateMcpCall = (_, _) => connectedToolsOn,
        ApproveSensitiveTool = (call, _) => Task.FromResult(approve(call)),
    };

    [Fact]
    public async Task A_connected_server_call_on_the_workspace_route_asks_for_the_exact_call()
    {
        using var box = new Sandbox("workspace-mcp-approval");
        var (connected, log) = Connected(box);
        var asked = new List<McpCallApproval>();
        var adapter = new ScriptedAdapter(box.Platform, Call(connected, "transferFunds", new { to = "acct-1", amount = 10 }), "Done");
        var result = await Gateway(box).RunAsync(adapter, Detection, WorkspaceCall(box, connected, call => { asked.Add(call); return false; }), default, hostedServer: Workspace);
        Assert.True(result.Success);
        var approval = Assert.Single(asked);
        Assert.Equal(connected.Name, approval.Server);
        Assert.Equal("transferFunds", approval.Tool);
        Assert.DoesNotContain("tools/call", ReadLog(log));
        Assert.Contains("User approval was not granted", adapter.Invocations[1].Prompt);
    }

    [Fact]
    public async Task With_connected_tools_off_the_call_is_refused_even_when_approved()
    {
        using var box = new Sandbox("workspace-mcp-off");
        var (connected, log) = Connected(box);
        var adapter = new ScriptedAdapter(box.Platform, Call(connected, "list_items", new { }), "Done");
        // As on every other route, the Connected tools switch is read again right before dispatch and refuses the call.
        var result = await Gateway(box).RunAsync(adapter, Detection, WorkspaceCall(box, connected, _ => true, connectedToolsOn: false), default, hostedServer: Workspace);
        Assert.Equal(RunOutcome.Unavailable, result.Outcome);
        Assert.DoesNotContain("tools/call", ReadLog(log));
    }

    [Fact]
    public async Task Only_the_workspace_server_reaches_the_agent_natively_and_codex_full_pre_approves_only_that_one()
    {
        using var box = new Sandbox("workspace-mcp-native");
        var (connected, _) = Connected(box);
        var adapter = new ScriptedAdapter(box.Platform, "Done");
        await Gateway(box).RunAsync(adapter, Detection, WorkspaceCall(box, connected, _ => true), default, hostedServer: Workspace);
        var sent = Assert.Single(adapter.Invocations);
        Assert.Same(Workspace, Assert.Single(sent.McpServers));
        Assert.True(sent.WorkspaceMcpOnly);
        Assert.Contains("T-Rex TOOLS:", sent.Prompt);
        var args = CodexAdapter.BuildArguments(sent, "last.txt");
        Assert.Contains("mcp_servers.trex_workspace.default_tools_approval_mode=\"approve\"", args);
        Assert.DoesNotContain(args, arg => arg.StartsWith("mcp_servers." + connected.Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_per_call_check_every_server_stays_native_as_before()
    {
        using var box = new Sandbox("workspace-mcp-unchanged");
        var (connected, _) = Connected(box);
        var adapter = new ScriptedAdapter(box.Platform, "Done");
        Action<string> stream = _ => { };
        await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Use the workspace", WorkingDirectory = box.Project, McpServers = [connected, Workspace], WorkspaceMcpOnly = true, OnResponseText = stream,
        }, default, hostedServer: Workspace);
        var sent = Assert.Single(adapter.Invocations);
        Assert.Equal([connected, Workspace], sent.McpServers);
        Assert.True(sent.WorkspaceMcpOnly);
        // The workspace route streamed its reply before it went through the gateway; a call passed straight through still does.
        Assert.Same(stream, sent.OnResponseText);
    }

    [Fact]
    public async Task Other_routes_are_unchanged_by_the_workspace_parameter()
    {
        using var box = new Sandbox("workspace-mcp-other-routes");
        var (connected, _) = Connected(box);
        var adapter = new ScriptedAdapter(box.Platform, "Done");
        await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Answer", WorkingDirectory = box.Project, McpServers = [connected], OnResponseText = _ => { },
        }, default);
        var sent = Assert.Single(adapter.Invocations);
        Assert.Equal([connected], sent.McpServers);
        Assert.Null(sent.OnResponseText);
    }

    private sealed class ScriptedAdapter(IPlatformService platform, params string[] replies) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Invocations { get; } = [];
        public override string Id => "scripted";
        public override string Name => "Scripted";
        public override string Provider => "Local";
        public override string Description => "Scripted boundary adapter";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Mcp, Capability.Skills };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            Invocations.Add(invocation);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = replies[Math.Min(Invocations.Count, replies.Length) - 1] });
        }
    }
}
