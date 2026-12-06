using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 119: the MCP tools switch reaches Claude Code. Off (without Full Access), Claude Code is started with --strict-mcp-config, so it
/// starts only the servers T-Rex supplies and none from its own user or project settings. On, the argument list is exactly the one T-Rex built
/// before: the servers set up in Claude Code itself stay available.
/// </summary>
public sealed class McpSwitchReachesClaudeTests
{
    private static readonly McpServerSpec Supplied = new("trex_supplied", "fixture-server", [], new Dictionary<string, string>());

    private static AgentInvocation Call(bool mcpOff, params McpServerSpec[] servers) => new()
    {
        Prompt = "x", WorkingDirectory = Path.GetTempPath(), McpSwitchedOff = mcpOff, McpServers = servers,
    };

    private static List<string> ConfiguredServers(List<string> args) =>
        JsonDocument.Parse(args[args.IndexOf("--mcp-config") + 1]).RootElement.GetProperty("mcpServers").EnumerateObject().Select(server => server.Name).ToList();

    [Fact]
    public void With_MCP_tools_off_Claude_starts_no_server_from_its_own_settings()
    {
        var args = ClaudeCodeAdapter.BuildArguments(Call(mcpOff: true));
        Assert.Single(args, arg => arg == "--strict-mcp-config");
        Assert.Single(args, arg => arg == "--mcp-config");
        Assert.Empty(ConfiguredServers(args));
    }

    [Fact]
    public void With_MCP_tools_off_Claude_still_gets_a_server_T_Rex_supplies()
    {
        var args = ClaudeCodeAdapter.BuildArguments(Call(mcpOff: true, Supplied));
        Assert.Contains("--strict-mcp-config", args);
        Assert.Single(args, arg => arg == "--mcp-config");
        Assert.Equal(["trex_supplied"], ConfiguredServers(args));
    }

    [Fact]
    public void With_MCP_tools_on_the_argument_list_is_unchanged()
    {
        Assert.DoesNotContain("--strict-mcp-config", ClaudeCodeAdapter.BuildArguments(Call(mcpOff: false)));
        Assert.DoesNotContain("--mcp-config", ClaudeCodeAdapter.BuildArguments(Call(mcpOff: false)));
        var withServer = ClaudeCodeAdapter.BuildArguments(Call(mcpOff: false, Supplied));
        Assert.DoesNotContain("--strict-mcp-config", withServer);
        Assert.Equal(["trex_supplied"], ConfiguredServers(withServer));
    }

    [Fact]
    public void The_capability_gateway_keeps_the_switch_when_it_copies_an_invocation()
    {
        var copy = typeof(Trex.Core.Connections.AgentCapabilityGateway).GetMethod("Copy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var copied = (AgentInvocation)copy.Invoke(null, [Call(mcpOff: true), "y", Array.Empty<McpServerSpec>()])!;
        Assert.True(copied.McpSwitchedOff);
    }

    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";

    private static async Task<AgentInvocation> FirstCallAsync(Sandbox box, bool mcpTools)
    {
        var leader = FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done });
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Look at the project.", Leader = leader, Members = [leader],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AskBeforeWrites = false,
            Permissions = new PermissionSettings { McpTools = mcpTools },
        }, new AgentRegistry(box.Platform, [leader.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        await engine.RunAsync(default);
        return ((FixtureAdapter)leader.Adapter).Invocations[0];
    }

    [Fact]
    public async Task The_engine_sets_the_switch_only_from_the_MCP_tools_setting()
    {
        using var box = new Sandbox("mcp-switch-engine");
        Assert.True((await FirstCallAsync(box, mcpTools: false)).McpSwitchedOff);
        Assert.False((await FirstCallAsync(box, mcpTools: true)).McpSwitchedOff);
    }
}
