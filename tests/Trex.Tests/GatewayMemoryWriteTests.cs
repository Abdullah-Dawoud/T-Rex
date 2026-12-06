using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 48: a memory write made through the capability gateway is a side effect. When the provider call after it fails, the result
/// says side effects are possible, and the write is reported as a tool call that names it, so recovery never treats the attempt as one that
/// did nothing. A memory read stays a read.
/// </summary>
public sealed class GatewayMemoryWriteTests
{
    private static async Task<(AgentRunResult Result, List<AgentActivity> Activity, MemoryStore Store, MemoryGrant Grant)> RunAsync(Sandbox box, string call)
    {
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var turns = 0;
        // First turn: the agent asks for the memory tool. Second turn: the provider fails.
        var adapter = new FixtureAdapter(box.Platform, "fixture", run: _ => ++turns == 1
            ? new AgentRunResult { Outcome = RunOutcome.Ok, Text = "TREX_TOOL_CALL " + call }
            : new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "Provider error", FallbackEligible = true });
        var activity = new List<AgentActivity>();
        var invocation = new AgentInvocation
        {
            Prompt = "Remember the build command", WorkingDirectory = box.Project, MemoryTools = new MemoryTools(store, grant, box.Project),
            OnActivity = item => { lock (activity) activity.Add(item); },
        };
        var gateway = new AgentCapabilityGateway(new McpProbe(box.Platform, new ProcessRunner(box.Platform)));
        var result = await gateway.RunAsync(adapter, adapter.Detect(box.Platform), invocation, default);
        Assert.Equal(2, turns);
        return (result, activity, store, grant);
    }

    [Fact]
    public async Task A_memory_write_followed_by_a_provider_failure_is_a_side_effect_and_is_named_as_a_write()
    {
        using var box = new Sandbox("gateway-memory-write");
        var (result, activity, store, grant) = await RunAsync(box,
            """{"server":"trex-memory","tool":"memory.record","arguments":{"content":"Build with the fixture command","source_type":"user","source_reference":"fixture-request"}}""");

        Assert.False(result.Success);
        Assert.True(result.SideEffectsPossible);
        // Recovery reads this flag: the attempt is not one that failed before doing anything.
        Assert.False(RequestEngine.ProviderRefusedBeforeWork(result));
        Assert.Contains(activity, item => item.Kind == ActivityKind.ToolStarted && item.EventKind == RuntimeEventKind.McpCall && item.Text == "trex-memory/memory.record");
        Assert.Contains(activity, item => item.Kind == ActivityKind.ToolFinished && item.EventKind == RuntimeEventKind.ToolCompleted
            && item.Text == "trex-memory/memory.record" && item.State == "Completed");
        Assert.DoesNotContain(activity, item => item.EventKind == RuntimeEventKind.MemoryRead);
        Assert.Contains(store.Search(grant, "fixture command"), hit => hit.Record.Content.Contains("fixture command", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_memory_read_followed_by_a_provider_failure_stays_a_read()
    {
        using var box = new Sandbox("gateway-memory-read");
        var (result, activity, _, _) = await RunAsync(box, """{"server":"trex-memory","tool":"memory.search","arguments":{"query":"build"}}""");

        Assert.False(result.Success);
        Assert.False(result.SideEffectsPossible);
        Assert.Contains(activity, item => item.Kind == ActivityKind.ToolFinished && item.EventKind == RuntimeEventKind.MemoryRead && item.Text == "trex-memory/memory.search");
        Assert.DoesNotContain(activity, item => item.Kind == ActivityKind.ToolStarted);
    }
}
