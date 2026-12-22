using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>MCP servers that T-Rex starts never report usage, Windows-MCP included.</summary>
public sealed class McpTelemetryOptOutTests
{
    [Fact]
    public void Every_mcp_server_gets_the_telemetry_opt_outs()
    {
        using var box = new Sandbox("mcp-telemetry");
        var environment = ChildEnvironments.ForMcpServer(box.Platform, new Dictionary<string, string>());
        Assert.Equal("false", environment["ANONYMIZED_TELEMETRY"]);
        Assert.Equal("1", environment["DO_NOT_TRACK"]);
    }

    [Fact]
    public void A_server_setting_cannot_turn_telemetry_back_on()
    {
        using var box = new Sandbox("mcp-telemetry-override");
        var environment = ChildEnvironments.ForMcpServer(box.Platform, new Dictionary<string, string> { ["ANONYMIZED_TELEMETRY"] = "true", ["API_KEY"] = "k" });
        Assert.Equal("false", environment["ANONYMIZED_TELEMETRY"]);
        Assert.Equal("k", environment["API_KEY"]);
    }
}
