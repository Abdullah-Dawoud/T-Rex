using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 34: an imported MCP server gets the settings of the section it was read from, never those of another server with the same
/// name elsewhere in the file. The values are placeholders, never real tokens.
/// </summary>
public sealed class McpImportSectionTests
{
    private const string ClaudeJson = """
        {
          "mcpServers": { "tracker": { "url": "https://global.example.invalid/mcp", "headers": { "Authorization": "Bearer placeholder-global" } } },
          "projects": {
            "PROJECT": { "mcpServers": { "tracker": { "url": "https://project.example.invalid/mcp", "headers": { "Authorization": "Bearer placeholder-project" } } } }
          }
        }
        """;

    [Fact]
    public void A_project_server_gets_its_own_token_and_the_global_one_gets_its_own()
    {
        using var sandbox = new Sandbox("mcp-import-section");
        var path = Path.Combine(sandbox.Root, "claude.json");
        File.WriteAllText(path, ClaudeJson.Replace("PROJECT", sandbox.Project.Replace("\\", "\\\\"), StringComparison.Ordinal));
        var found = McpConfigScanner.ParseJson(File.ReadAllText(path), "Claude Code", path, "mcpServers", sandbox.Project).ToList();
        var global = Assert.Single(found, server => server.Url.Contains("global", StringComparison.Ordinal));
        var project = Assert.Single(found, server => server.Url.Contains("project", StringComparison.Ordinal));
        Assert.True(McpConfigScanner.SettingsSourceKnown(project));
        Assert.Equal("Bearer placeholder-project", McpConfigScanner.ReadSettings(project)["Authorization"]);
        Assert.Equal("Bearer placeholder-global", McpConfigScanner.ReadSettings(global)["Authorization"]);
    }

    [Fact]
    public void A_server_whose_section_is_unknown_is_imported_without_settings()
    {
        using var sandbox = new Sandbox("mcp-import-unknown");
        var path = Path.Combine(sandbox.Root, "claude.json");
        File.WriteAllText(path, ClaudeJson);
        var server = new ExternalMcpServer { Source = "Claude Code", ConfigPath = path, Name = "tracker", Transport = "http", Url = "https://project.example.invalid/mcp", HeaderNames = ["Authorization"] };
        Assert.False(McpConfigScanner.SettingsSourceKnown(server));
        Assert.Empty(McpConfigScanner.ReadSettings(server));
    }

    [Theory]
    [InlineData("servers", """{ "servers": { "a": { "command": "x", "env": { "K": "placeholder-servers" } } }, "mcpServers": { "a": { "command": "y", "env": { "K": "placeholder-other" } } } }""", "placeholder-servers")]
    [InlineData("mcp.servers", """{ "mcp": { "servers": { "a": { "command": "x", "env": { "K": "placeholder-mcp-servers" } } } }, "servers": { "a": { "command": "y", "env": { "K": "placeholder-other" } } } }""", "placeholder-mcp-servers")]
    public void Settings_come_from_the_format_section_only(string format, string json, string expected)
    {
        using var sandbox = new Sandbox("mcp-import-format");
        var path = Path.Combine(sandbox.Root, "config.json");
        File.WriteAllText(path, json);
        var server = Assert.Single(McpConfigScanner.ParseJson(json, "Editor", path, format));
        Assert.Equal(expected, McpConfigScanner.ReadSettings(server)["K"]);
    }
}
