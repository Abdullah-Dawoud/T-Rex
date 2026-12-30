using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 20: each request gets its own control-bridge definition. A relay started with it is served with that request's project and
/// switches; the window's own definition keeps the window's. Nothing about a request's call is read from what is on screen.
/// </summary>
public sealed class ControlBridgeContextTests
{
    private static readonly ControlPermissions All = new(true, true, true);

    private static TrexControlBridge Bridge(List<ControlContext?> seen, Func<ControlPermissions> window) => new(
    [
        new ControlTool("file_open", "Show a file.", new { }, [], (_, _) => { seen.Add(TrexControlBridge.CallContext); return Task.FromResult<object?>(new { ok = true }); }),
        new ControlTool("terminal_run", "Run.", new { }, [], (_, _) => { seen.Add(TrexControlBridge.CallContext); return Task.FromResult<object?>(new { ok = true }); })
            { Requires = ControlRequirement.RunCommands },
    ], window);

    /// <summary>Connects the way the relay does, presents the definition's token and makes one tools/call.</summary>
    private static async Task<JsonElement> CallThroughPipeAsync(Trex.Core.Agents.McpServerSpec spec, string tool)
    {
        using var client = new NamedPipeClientStream(".", spec.SecretEnvironment["TREX_CONTROL_PIPE"], PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(5000);
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        await writer.WriteLineAsync(spec.SecretEnvironment["TREX_CONTROL_TOKEN"]);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = tool, arguments = new { } } }));
        await writer.FlushAsync();
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(line);
        return JsonDocument.Parse(line).RootElement.GetProperty("result").Clone();
    }

    [Fact]
    public async Task A_request_definition_is_served_with_that_request_context_and_the_window_definition_with_none()
    {
        var seen = new List<ControlContext?>();
        await using var bridge = Bridge(seen, () => All);
        var projectA = new ControlContext(Path.Combine(Path.GetTempPath(), "project-a"), () => All, () => true);
        var spec = bridge.Lease(projectA);
        Assert.Equal(bridge.Spec.SecretEnvironment["TREX_CONTROL_PIPE"], spec.SecretEnvironment["TREX_CONTROL_PIPE"]);
        Assert.NotEqual(bridge.Spec.SecretEnvironment["TREX_CONTROL_TOKEN"], spec.SecretEnvironment["TREX_CONTROL_TOKEN"]);
        Assert.NotEqual(spec.SecretEnvironment["TREX_CONTROL_TOKEN"], bridge.Lease(projectA).SecretEnvironment["TREX_CONTROL_TOKEN"]);

        Assert.False((await CallThroughPipeAsync(spec, "file_open")).GetProperty("isError").GetBoolean());
        Assert.False((await CallThroughPipeAsync(bridge.Spec, "file_open")).GetProperty("isError").GetBoolean());
        Assert.Equal(2, seen.Count);
        Assert.Same(projectA, seen[0]);
        Assert.Null(seen[1]);
    }

    [Fact]
    public async Task A_definition_limited_to_the_open_tools_never_runs_one_that_needs_a_question()
    {
        var seen = new List<ControlContext?>();
        await using var bridge = Bridge(seen, () => All);
        // Every switch is on and Full Access is granted: the limit is the definition's own, not the switches'.
        var open = bridge.Lease(new ControlContext(Path.Combine(Path.GetTempPath(), "project-a"), () => All, () => true), openOnly: true);
        var refused = await CallThroughPipeAsync(open, "terminal_run");
        Assert.True(refused.GetProperty("isError").GetBoolean());
        Assert.Empty(seen);
        Assert.False((await CallThroughPipeAsync(open, "file_open")).GetProperty("isError").GetBoolean());
        Assert.Single(seen);
        foreach (var asks in new[] { "terminal_run", "browser_open", "browser_click", "browser_type", "browser_key" }) Assert.DoesNotContain(asks, TrexControlBridge.ReadOnlyTools);
    }

    [Fact]
    public async Task A_request_switches_decide_its_calls_whatever_the_window_allows()
    {
        var seen = new List<ControlContext?>();
        // The project on screen has Full Access (the window allows the terminal); the request's own grant does not.
        await using var bridge = Bridge(seen, () => All);
        var parked = new ControlContext(Path.Combine(Path.GetTempPath(), "project-a"), () => new ControlPermissions(true, true, RunCommands: false), () => false);
        var result = await CallThroughPipeAsync(bridge.Lease(parked), "terminal_run");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("Run commands", result.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Empty(seen);
        // And the other way round: the request's own grant allows it while the window does not.
        await using var other = Bridge(seen, () => ControlPermissions.None);
        var granted = new ControlContext(Path.Combine(Path.GetTempPath(), "project-a"), () => All, () => true);
        Assert.False((await CallThroughPipeAsync(other.Lease(granted), "terminal_run")).GetProperty("isError").GetBoolean());
        Assert.Same(granted, Assert.Single(seen));
    }

    [Fact]
    public async Task The_context_is_set_only_for_the_call_it_belongs_to()
    {
        var seen = new List<ControlContext?>();
        await using var bridge = Bridge(seen, () => All);
        var context = new ControlContext(Path.GetTempPath(), () => All, () => true);
        await bridge.CallAsync("file_open", JsonSerializer.SerializeToElement(new { }), context, default);
        await bridge.CallAsync("file_open", JsonSerializer.SerializeToElement(new { }), default);
        Assert.Same(context, seen[0]);
        Assert.Null(seen[1]);
        Assert.Null(TrexControlBridge.CallContext);
    }
}
