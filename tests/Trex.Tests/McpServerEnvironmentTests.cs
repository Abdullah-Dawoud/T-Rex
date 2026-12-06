using System.Text.Json;
using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>
/// Work order item 33: two hosted MCP servers with different tokens keep their own tokens on a native route. Every custom hosted server uses
/// the variable name MCP_ACCESS_TOKEN; before, the process environment was one namespace and the last token replaced the others. The tests
/// record which variable each server's header reads and which value that variable carries; the values are placeholders, never real tokens.
/// </summary>
public sealed class McpServerEnvironmentTests
{
    private static McpServerSpec Hosted(string name, string url, string token) =>
        new(name, "", [], new Dictionary<string, string> { ["MCP_ACCESS_TOKEN"] = token }, url, "MCP_ACCESS_TOKEN");

    private static readonly McpServerSpec First = Hosted("first", "https://first.example.invalid/mcp", "placeholder-token-first");
    private static readonly McpServerSpec Second = Hosted("second", "https://second.example.invalid/mcp", "placeholder-token-second");

    private static AgentInvocation Call(params McpServerSpec[] servers) => new() { Prompt = "x", WorkingDirectory = Path.GetTempPath(), McpServers = servers };

    private static string ValueAfter(List<string> args, string prefix) => args.Single(arg => arg.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..].Trim('"');

    [Fact]
    public void Codex_gives_each_hosted_server_its_own_token_variable_and_each_variable_carries_that_servers_token()
    {
        var args = CodexAdapter.BuildArguments(Call(First, Second), "last.txt");
        var first = ValueAfter(args, "mcp_servers.first.bearer_token_env_var=");
        var second = ValueAfter(args, "mcp_servers.second.bearer_token_env_var=");
        Assert.NotEqual(first, second);
        var (values, withheld) = McpServerEnvironment.For([First, Second], localByOwnName: true);
        Assert.Empty(withheld);
        Assert.Equal("placeholder-token-first", values[first]);
        Assert.Equal("placeholder-token-second", values[second]);
        Assert.False(values.ContainsKey("MCP_ACCESS_TOKEN"));
        Assert.DoesNotContain(args, arg => arg.Contains("placeholder-token", StringComparison.Ordinal));
    }

    [Fact]
    public void Claude_expands_each_servers_own_variable_in_its_own_header_and_environment()
    {
        var local = new McpServerSpec("local", "node", ["server.js"], new Dictionary<string, string> { ["MCP_ACCESS_TOKEN"] = "placeholder-token-local" });
        var args = ClaudeCodeAdapter.BuildArguments(Call(First, Second, local));
        Assert.DoesNotContain(args, arg => arg.Contains("placeholder-token", StringComparison.Ordinal));
        var config = JsonDocument.Parse(args[args.IndexOf("--mcp-config") + 1]).RootElement.GetProperty("mcpServers");
        string Variable(string header) => header["Bearer ${".Length..^1];
        var first = Variable(config.GetProperty("first").GetProperty("headers").GetProperty("Authorization").GetString()!);
        var second = Variable(config.GetProperty("second").GetProperty("headers").GetProperty("Authorization").GetString()!);
        // A local server still sees its own variable name; Claude Code fills it from the scoped one.
        var localValue = config.GetProperty("local").GetProperty("env").GetProperty("MCP_ACCESS_TOKEN").GetString()!;
        Assert.Equal(3, new[] { first, second, localValue["${".Length..^1] }.Distinct().Count());
        var (values, withheld) = McpServerEnvironment.For([First, Second, local], localByOwnName: false);
        Assert.Empty(withheld);
        Assert.Equal("placeholder-token-first", values[first]);
        Assert.Equal("placeholder-token-second", values[second]);
        Assert.Equal("placeholder-token-local", values[localValue["${".Length..^1]]);
    }

    [Fact]
    public void Codex_withholds_a_local_variable_that_two_local_servers_set_differently_and_names_it_without_its_value()
    {
        var a = new McpServerSpec("a", "node", ["a.js"], new Dictionary<string, string> { ["SERVICE_TOKEN"] = "placeholder-a", ["ONLY_A"] = "placeholder-only-a" });
        var b = new McpServerSpec("b", "node", ["b.js"], new Dictionary<string, string> { ["SERVICE_TOKEN"] = "placeholder-b" });
        var secrets = McpServerEnvironment.For([a, b], localByOwnName: true);
        Assert.Equal(["SERVICE_TOKEN"], secrets.Withheld);
        Assert.False(secrets.Values.ContainsKey("SERVICE_TOKEN"));
        Assert.Equal("placeholder-only-a", secrets.Values["ONLY_A"]);
        // An inherited value of the same name does not stand in for the withheld one.
        var environment = new Dictionary<string, string?> { ["SERVICE_TOKEN"] = "inherited", ["PATH"] = "p" };
        McpServerEnvironment.Apply(environment, secrets);
        Assert.False(environment.ContainsKey("SERVICE_TOKEN"));
        Assert.Equal("p", environment["PATH"]);
        var notice = McpServerEnvironment.WithheldNotice(secrets.Withheld);
        Assert.Contains("SERVICE_TOKEN", notice);
        Assert.DoesNotContain("placeholder", notice);
    }

    [Fact]
    public void Local_servers_that_agree_on_a_value_keep_it_under_its_own_name_for_codex()
    {
        var a = new McpServerSpec("a", "node", ["a.js"], new Dictionary<string, string> { ["SERVICE_TOKEN"] = "placeholder-same" });
        var b = new McpServerSpec("b", "node", ["b.js"], new Dictionary<string, string> { ["SERVICE_TOKEN"] = "placeholder-same" });
        var secrets = McpServerEnvironment.For([a, b], localByOwnName: true);
        Assert.Empty(secrets.Withheld);
        Assert.Equal("placeholder-same", secrets.Values["SERVICE_TOKEN"]);
    }
}
