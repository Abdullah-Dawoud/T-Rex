using Trex.Core.Connections;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The MCP acknowledgement used to be keyed on source and name only, so a config that later changed its command, arguments or address kept the
/// old approval and T-Rex ran a definition nobody had seen. An approval now names the definition it was given for, and a change is a change.
/// </summary>
public sealed class McpConsentTests
{
    private static ExternalMcpServer Server(string command = "npx", params string[] args) => new()
    {
        Source = "Claude Desktop",
        ConfigPath = "/home/person/.config/Claude/claude_desktop_config.json",
        Name = "filesystem",
        Transport = "stdio",
        Command = command,
        Args = args,
    };

    private static ExternalMcpServer Hosted(string url) => new()
    {
        Source = "Cursor",
        ConfigPath = "/home/person/.cursor/mcp.json",
        Name = "remote",
        Transport = "http",
        Url = url,
    };

    [Fact]
    public void Nothing_approved_is_not_approved()
    {
        Assert.False(McpConsent.IsApproved(Server("npx", "-y", "server-fs"), []));
    }

    [Fact]
    public void The_definition_that_was_approved_stays_approved()
    {
        var server = Server("npx", "-y", "server-fs");

        var approved = new[] { McpConsent.Entry(server.Key, McpConsent.Definition(server)) };

        Assert.True(McpConsent.IsApproved(server, approved));
        Assert.Null(McpConsent.ChangedFrom(server, approved));
    }

    [Fact]
    public void A_changed_command_or_argument_asks_again_and_shows_what_changed()
    {
        var before = Server("npx", "-y", "server-fs@1.0.0");
        var approved = new[] { McpConsent.Entry(before.Key, McpConsent.Definition(before)) };
        var after = Server("npx", "-y", "server-fs@2.0.0");

        Assert.False(McpConsent.IsApproved(after, approved));
        Assert.Equal(McpConsent.Definition(before), McpConsent.ChangedFrom(after, approved));
    }

    [Fact]
    public void A_changed_address_on_a_hosted_server_asks_again()
    {
        var before = Hosted("https://tools.example.com/mcp");
        var approved = new[] { McpConsent.Entry(before.Key, McpConsent.Definition(before)) };

        Assert.False(McpConsent.IsApproved(Hosted("https://elsewhere.example.com/mcp"), approved));
    }

    [Fact]
    public void An_old_acknowledgement_that_named_no_definition_asks_again_without_inventing_a_diff()
    {
        var server = Server("npx", "-y", "server-fs");

        var legacy = new[] { server.Key };

        Assert.False(McpConsent.IsApproved(server, legacy));
        Assert.Null(McpConsent.ChangedFrom(server, legacy));
    }

    [Fact]
    public void One_tools_approval_does_not_cover_another_tools_server_of_the_same_name()
    {
        var claude = Server("npx", "-y", "server-fs");
        var cursor = claude with { Source = "Cursor", ConfigPath = "/home/person/.cursor/mcp.json" };
        var approved = new[] { McpConsent.Entry(claude.Key, McpConsent.Definition(claude)) };

        Assert.False(McpConsent.IsApproved(cursor, approved));
    }
}
