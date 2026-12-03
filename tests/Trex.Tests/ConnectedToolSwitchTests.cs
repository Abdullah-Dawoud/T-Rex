using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>M2: the MCP tools switch covers browser and computer tool servers, at dispatch and before every call.</summary>
public sealed class ConnectedToolSwitchTests
{
    private static McpServerSpec Spec(string name) => new(name, "npx", ["-y", name], new Dictionary<string, string>());

    [Fact]
    public void A_browser_tool_server_call_is_refused_once_the_MCP_tools_switch_is_off()
    {
        var permissions = new PermissionSettings { McpTools = true };
        var browserTool = Spec("playwright_mcp");
        Assert.True(RequestEngine.ConnectedToolCallAllowed("playwright_mcp", [browserTool], permissions));
        permissions.McpTools = false;
        Assert.False(RequestEngine.ConnectedToolCallAllowed("playwright_mcp", [browserTool], permissions));
        // T-Rex's own servers are not connected tools and keep their own checks.
        Assert.True(RequestEngine.ConnectedToolCallAllowed("trex_control", [browserTool], permissions));
    }

    [Fact]
    public void Codex_auto_approves_only_servers_T_Rex_explicitly_decided_for()
    {
        var invocation = new AgentInvocation { Prompt = "x", WorkingDirectory = ".", McpServers = [Spec("connected"), Spec("gated") with { ToolsPreApproved = true }] };
        var args = string.Join(" ", CodexAdapter.BuildArguments(invocation, "last.txt"));
        Assert.DoesNotContain("mcp_servers.connected.default_tools_approval_mode", args);
        Assert.Contains("mcp_servers.gated.default_tools_approval_mode=\"approve\"", args);
    }
}
