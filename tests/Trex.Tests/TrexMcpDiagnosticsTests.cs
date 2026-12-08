using Trex.Core.Connections;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexMcpDiagnosticsTests
{
    [Fact]
    public async Task Real_local_protocol_distinguishes_connection_from_authorized_operation_and_agent_access()
    {
        using var box = new Sandbox("diagnostic"); var core = box.Core();
        var log = Path.Combine(box.Root, "requests.log");
        var skill = core.Skills.AddMcpServer("Local diagnostic fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_LOG"] = log });
        var diagnostics = new McpDiagnostics(box.Platform, core.Skills, core.McpProbe, core.ConnectionChecks);
        var connected = await diagnostics.RunAsync(skill.Id, false, default);
        Assert.True(connected.Ok, connected.Message); Assert.False(connected.ToolVerified);
        Assert.DoesNotContain("resources/read", File.ReadAllLines(log)); Assert.DoesNotContain("tools/call", File.ReadAllLines(log));
        var verified = await diagnostics.RunAsync(skill.Id, true, default);
        Assert.True(verified.Ok, verified.Message); Assert.True(verified.ToolVerified); Assert.Equal("resources/read", verified.Tool);
        Assert.Contains("resources/read", File.ReadAllLines(log)); Assert.Null(core.ConnectionChecks.Get(skill.Id));
        Assert.True(verified.DurationMs > 0); Assert.Contains("real MCP", verified.Scope);
        Assert.DoesNotContain("Connected document contents", File.ReadAllText(Path.Combine(box.Home, "connection-checks.json")));
        var row = Assert.Single(CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>())), item => item.Id == skill.Id);
        Assert.Equal("Tool verified · agent unverified", row.Status);
        core.ConnectionChecks.RecordHandshake(new() { SkillId = skill.Id, Agent = "Old server check", Ok = false,
            At = verified.At.AddSeconds(-1), Configuration = verified.Configuration, Message = "Old failure before repair" });
        var repaired = Assert.Single(CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>())), item => item.Id == skill.Id);
        Assert.Equal("Tool verified · agent unverified", repaired.Status);
        core.Skills.SetPermission(skill.Id, SkillPermission.Mcp, PermissionChoice.Deny);
        var denied = await diagnostics.RunAsync(skill.Id, true, default);
        Assert.False(denied.Ok); Assert.Contains("blocked", denied.Message);
        Assert.NotEqual(verified.Configuration, denied.Configuration);
        core.ConnectionChecks.Forget(skill.Id); Assert.Null(core.ConnectionChecks.GetDiagnostic(skill.Id));
    }

    [Theory]
    [InlineData("tools-only", true, "Connected, and its tool descriptions checked. There is no harmless read to try on this one.")]
    [InlineData("invalid-schema", false, "invalid input schema")]
    [InlineData("crash", false, "failed")]
    [InlineData("invalid-resource", false, "invalid contents")]
    public async Task Unknown_read_names_and_broken_servers_do_not_produce_verified_evidence(string mode, bool connected, string message)
    {
        using var box = new Sandbox("diagnostic-failure"); var core = box.Core(); var log = Path.Combine(box.Root, "requests.log");
        var skill = core.Skills.AddMcpServer("Diagnostic failure fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_MODE"] = mode, ["FAKE_MCP_LOG"] = log });
        var result = await new McpDiagnostics(box.Platform, core.Skills, core.McpProbe, core.ConnectionChecks).RunAsync(skill.Id, true, default);
        Assert.Equal(connected, result.Ok); Assert.False(result.ToolVerified); Assert.Contains(message, result.Message);
        Assert.NotEmpty(result.NextAction);
        if (File.Exists(log)) Assert.DoesNotContain("tools/call", File.ReadAllLines(log));
    }

    [Fact]
    public async Task Revocation_during_initialize_prevents_resource_read_and_stale_success()
    {
        using var box = new Sandbox("diagnostic-revoke"); var core = box.Core(); var log = Path.Combine(box.Root, "requests.log");
        var skill = core.Skills.AddMcpServer("Slow diagnostic fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_MODE"] = "slow-initialize", ["FAKE_MCP_LOG"] = log });
        var task = new McpDiagnostics(box.Platform, core.Skills, core.McpProbe, core.ConnectionChecks).RunAsync(skill.Id, true, default);
        for (var i = 0; i < 100 && !File.Exists(log); i++) await Task.Delay(20);
        Assert.True(File.Exists(log));
        core.Skills.SetPermission(skill.Id, SkillPermission.Mcp, PermissionChoice.Deny);
        var result = await task; Assert.False(result.Ok); Assert.Contains("changed", result.Message);
        Assert.DoesNotContain("resources/read", File.ReadAllLines(log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_and_cancel_stop_the_local_server_and_keep_repair_guidance(bool cancel)
    {
        using var box = new Sandbox("diagnostic-cancel"); var core = box.Core();
        var skill = core.Skills.AddMcpServer("Unresponsive fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_MODE"] = "timeout" });
        using var cancellation = new CancellationTokenSource(); if (cancel) cancellation.CancelAfter(250);
        var result = await new McpDiagnostics(box.Platform, core.Skills, core.McpProbe, core.ConnectionChecks)
            .RunAsync(skill.Id, true, cancellation.Token, TimeSpan.FromMilliseconds(500));
        Assert.False(result.Ok); Assert.False(result.ToolVerified); Assert.Contains(cancel ? "cancelled" : "timed out", result.Message);
        Assert.NotEmpty(result.NextAction);
    }

    [Fact]
    public async Task Missing_runtime_is_diagnosed_before_process_start()
    {
        using var box = new Sandbox("diagnostic-path"); var core = box.Core();
        var skill = core.Skills.AddMcpServer("Broken command", "trex-nonexistent-runtime-4937", [], new Dictionary<string, string>());
        var result = await new McpDiagnostics(box.Platform, core.Skills, core.McpProbe, core.ConnectionChecks).RunAsync(skill.Id, false, default);
        Assert.False(result.Ok); Assert.Contains("runtime was not found", result.Message); Assert.Contains("command path", result.NextAction);
    }
}
