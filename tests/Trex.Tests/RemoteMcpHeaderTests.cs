using System.Net;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// Work order item 35: a hosted MCP server whose only credential is a named header (X-API-Key) had that value sent as
/// "Authorization: Bearer", and a server with a base URL and a key could have the URL sent as the token, because the first setting
/// was promoted. Settings are now sent only under the header names they have. All values are placeholders.
/// </summary>
public sealed class RemoteMcpHeaderTests
{
    private const string Key = "placeholder-api-key-0001";

    [Fact]
    public void A_server_whose_only_credential_is_X_API_Key_maps_it_to_that_header_and_not_to_a_bearer_token()
    {
        var mapped = RemoteMcpCredentials.Map(new Dictionary<string, string> { ["X-API-Key"] = Key }, ["X-API-Key"]);
        Assert.Null(mapped.BearerToken);
        Assert.Equal(Key, mapped.Headers["X-API-Key"]);
        Assert.Empty(mapped.NotSent);
    }

    [Fact]
    public void A_server_with_a_base_URL_and_an_API_key_sends_the_key_and_never_the_URL()
    {
        var values = new Dictionary<string, string> { ["API_BASE_URL"] = "https://api.example.invalid", ["X-API-Key"] = Key };
        var mapped = RemoteMcpCredentials.Map(values, ["X-API-Key"]);
        Assert.Null(mapped.BearerToken);
        Assert.Equal(Key, Assert.Single(mapped.Headers).Value);
        Assert.Equal(["API_BASE_URL"], mapped.NotSent);
        Assert.DoesNotContain(mapped.Describe(), line => line.Contains("example.invalid", StringComparison.Ordinal));
        Assert.DoesNotContain(mapped.Describe(), line => line.Contains(Key, StringComparison.Ordinal));
    }

    [Fact]
    public void An_Authorization_header_is_still_the_bearer_token()
    {
        Assert.Equal(Key, RemoteMcpCredentials.Map(new Dictionary<string, string> { ["Authorization"] = "Bearer " + Key }, ["Authorization"]).BearerToken);
        Assert.Equal(Key, RemoteMcpCredentials.Map(new Dictionary<string, string> { ["Authorization"] = Key }, ["Authorization"]).BearerToken);
        var basic = RemoteMcpCredentials.Map(new Dictionary<string, string> { ["Authorization"] = "Basic " + Key }, ["Authorization"]);
        Assert.Null(basic.BearerToken);
        Assert.Equal(["Authorization"], basic.NotSent);
    }

    [Fact]
    public async Task An_imported_X_API_Key_server_is_stored_and_sent_as_X_API_Key_not_as_Authorization()
    {
        using var box = new Sandbox();
        var skills = new SkillManager(box.Platform);
        var mapped = RemoteMcpCredentials.Map(new Dictionary<string, string> { ["X-API-Key"] = Key }, ["X-API-Key"]);
        var port = FreePort();
        var skill = skills.AddRemoteMcpServer("Keyed", $"https://127.0.0.1:{port}/mcp", mapped.BearerToken, headers: mapped.Headers);
        Assert.Equal("", skill.Manifest.Mcp!.BearerSecret);
        Assert.Equal("X-API-Key", Assert.Single(skill.Manifest.Mcp.SecretHeaders).Key);

        var servers = new List<McpServerSpec>();
        skills.AddApproved(skill, [], servers);
        var stored = Assert.Single(servers);
        Assert.Null(stored.BearerEnvironmentVariable);
        Assert.Equal([KeyValuePair.Create("X-API-Key", Key)], stored.HeaderValues());

        // The same spec at a local plain-http listener: the request carries X-API-Key and no Authorization header.
        var spec = stored with { Url = $"http://127.0.0.1:{port}/mcp/" };
        using var listener = new HttpListener();
        listener.Prefixes.Add(spec.Url);
        listener.Start();
        var seen = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            var headers = (context.Request.Headers["X-API-Key"], context.Request.Headers["Authorization"]);
            context.Response.StatusCode = 500;
            context.Response.Close();
            return headers;
        });
        await new McpProbe(box.Platform, new ProcessRunner(box.Platform)).TestAsync(spec, CancellationToken.None);
        var (apiKey, authorization) = await seen;
        Assert.Equal(Key, apiKey);
        Assert.Null(authorization);
    }

    [Fact]
    public void Native_agents_read_each_named_header_from_its_own_variable_and_never_get_the_value_as_an_argument()
    {
        var spec = new McpServerSpec("keyed", "", [], new Dictionary<string, string> { ["MCP_HEADER_X_API_KEY"] = Key }, "https://keyed.example.invalid/mcp",
            SecretHeaders: new Dictionary<string, string> { ["X-API-Key"] = "MCP_HEADER_X_API_KEY" });
        var invocation = new AgentInvocation { Prompt = "x", WorkingDirectory = Path.GetTempPath(), McpServers = [spec] };
        var variable = McpServerEnvironment.Scoped(spec, "MCP_HEADER_X_API_KEY");

        var claude = ClaudeCodeAdapter.BuildArguments(invocation);
        var headers = JsonDocument.Parse(claude[claude.IndexOf("--mcp-config") + 1]).RootElement.GetProperty("mcpServers").GetProperty("keyed").GetProperty("headers");
        Assert.Equal("${" + variable + "}", headers.GetProperty("X-API-Key").GetString());
        Assert.False(headers.TryGetProperty("Authorization", out _));

        var codex = CodexAdapter.BuildArguments(invocation, "last.txt");
        Assert.Contains($"mcp_servers.keyed.env_http_headers={{\"X-API-Key\" = \"{variable}\"}}", codex);
        Assert.DoesNotContain(codex, arg => arg.Contains("bearer_token_env_var", StringComparison.Ordinal));
        Assert.DoesNotContain(claude.Concat(codex), arg => arg.Contains(Key, StringComparison.Ordinal));
        Assert.Equal(Key, McpServerEnvironment.For([spec], localByOwnName: true).Values[variable]);
    }

    [Fact]
    public void A_server_without_named_headers_keeps_its_fingerprint()
    {
        var plain = new McpServerSpec("s", "", [], new Dictionary<string, string>(), "https://s.example.invalid/mcp");
        var empty = plain with { SecretHeaders = new Dictionary<string, string>() };
        Assert.Equal(McpCallPolicy.Fingerprint(plain), McpCallPolicy.Fingerprint(empty));
        Assert.NotEqual(McpCallPolicy.Fingerprint(plain), McpCallPolicy.Fingerprint(plain with { SecretHeaders = new Dictionary<string, string> { ["X-API-Key"] = "MCP_HEADER_X_API_KEY" } }));
    }

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }
}
