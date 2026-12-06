using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 121: the capability gateway rebuilds the invocation before it calls the adapter. The rebuilt invocation carries the same
/// sub-agent settings (on or off, how many, which model) as the one T-Rex built, both when the gateway hands the call straight to the adapter
/// and when it runs its own tool loop.
/// </summary>
public sealed class GatewaySubagentSettingsTests
{
    private static AgentInvocation Invocation(string project, MemoryTools? memory = null) => new()
    {
        Prompt = "Answer", WorkingDirectory = project, SubagentsEnabled = false, MaxSubagents = 3, SubagentModel = "fixture-small-model",
        MemoryTools = memory,
    };

    private static void AssertSameSubagentSettings(AgentInvocation sent)
    {
        Assert.False(sent.SubagentsEnabled);
        Assert.Equal(3, sent.MaxSubagents);
        Assert.Equal("fixture-small-model", sent.SubagentModel);
    }

    [Fact]
    public async Task A_call_the_gateway_passes_straight_through_keeps_the_subagent_settings()
    {
        using var box = new Sandbox("gateway-subagents-direct");
        var adapter = new FixtureAdapter(box.Platform, "fixture");
        var gateway = new AgentCapabilityGateway(new McpProbe(box.Platform, new ProcessRunner(box.Platform)));
        var result = await gateway.RunAsync(adapter, adapter.Detect(box.Platform), Invocation(box.Project), default);
        Assert.True(result.Success);
        AssertSameSubagentSettings(Assert.Single(adapter.Invocations));
    }

    [Fact]
    public async Task A_call_in_the_gateway_tool_loop_keeps_the_subagent_settings()
    {
        using var box = new Sandbox("gateway-subagents-loop");
        var memory = new MemoryStore(Path.Combine(box.Home, "subagents.db"));
        var adapter = new FixtureAdapter(box.Platform, "fixture");
        var gateway = new AgentCapabilityGateway(new McpProbe(box.Platform, new ProcessRunner(box.Platform)));
        var tools = new MemoryTools(memory, MemoryGrant.User(memory.Project(box.Project).Id), box.Project);
        var result = await gateway.RunAsync(adapter, adapter.Detect(box.Platform), Invocation(box.Project, tools), default);
        Assert.True(result.Success);
        AssertSameSubagentSettings(Assert.Single(adapter.Invocations));
    }

    [Fact]
    public void Default_settings_stay_default_through_the_gateway_copy()
    {
        var copy = typeof(AgentCapabilityGateway).GetMethod("Copy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var copied = (AgentInvocation)copy.Invoke(null, [new AgentInvocation { Prompt = "x", WorkingDirectory = Path.GetTempPath() }, "y", Array.Empty<McpServerSpec>()])!;
        Assert.True(copied.SubagentsEnabled);
        Assert.Equal(0, copied.MaxSubagents);
        Assert.Null(copied.SubagentModel);
    }
}
