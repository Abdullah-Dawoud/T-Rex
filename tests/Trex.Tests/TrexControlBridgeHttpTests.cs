using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Xunit;

namespace Trex.Tests;

public sealed class TrexControlBridgeHttpTests
{
    private static ControlTool Echo(List<string> calls) => new("open_app", "Opens an app", new { name = new { type = "string" } }, ["name"],
        (arguments, _) => { lock (calls) calls.Add(arguments.GetRawText()); return Task.FromResult<object?>(new { ok = true }); });

    private static HttpRequestMessage Post(string url, string body, string? token, string? origin = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        message.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null) message.Headers.TryAddWithoutValidation("Origin", origin);
        return message;
    }

    [Fact]
    public async Task An_agent_lists_and_calls_the_tools_over_HTTP_with_the_token_and_nothing_else_gets_in()
    {
        var calls = new List<string>();
        await using var bridge = new TrexControlBridge([Echo(calls)], () => new ControlPermissions(true, true, true));
        var spec = bridge.HttpSpec(bridge.Spec);
        Assert.NotNull(spec);
        Assert.True(spec!.IsRemote);
        Assert.StartsWith("http://" + TrexControlBridge.LocalName + ":", spec.Url);
        // An address in numbers makes .NET look up the computer's own name first, five seconds on some Macs, and every agent run waits for it.
        Assert.Equal(!OperatingSystem.IsWindows(), new Uri(spec.Url!).HostNameType == UriHostNameType.Dns);
        Assert.True(new Uri(spec.Url!).IsLoopback);
        var token = spec.SecretEnvironment[spec.BearerEnvironmentVariable!];
        using var http = new HttpClient();
        var connected = 0;
        bridge.Connected += () => Interlocked.Increment(ref connected);

        using (var hello = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""", token)))
        {
            Assert.Equal(HttpStatusCode.OK, hello.StatusCode);
            Assert.Contains("\"tools\"", await hello.Content.ReadAsStringAsync());
        }
        Assert.Equal(1, connected);
        using (var note = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","method":"notifications/initialized"}""", token)))
            Assert.Equal(HttpStatusCode.Accepted, note.StatusCode);
        using (var list = await http.SendAsync(Post(spec.Url!, "{\n  \"jsonrpc\": \"2.0\",\n  \"id\": 2,\n  \"method\": \"tools/list\"\n}", token)))
            Assert.Contains("open_app", await list.Content.ReadAsStringAsync());
        using (var call = await http.SendAsync(Post(spec.Url!, """[{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"open_app","arguments":{"name":"paint"}}}]""", token)))
        {
            var body = await call.Content.ReadAsStringAsync();
            Assert.StartsWith("[", body);
            Assert.Contains("ok", body);
        }
        Assert.Single(calls);

        using (var none = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","id":4,"method":"tools/list"}""", null)))
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        using (var wrong = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","id":5,"method":"tools/list"}""", new string('A', token.Length))))
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        using (var page = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"open_app","arguments":{"name":"x"}}}""", token, "https://example.com")))
            Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        using (var elsewhere = await http.SendAsync(Post(spec.Url!.Replace("/mcp", "/other"), "{}", token)))
            Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        using (var stream = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, spec.Url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } }))
            Assert.Equal(HttpStatusCode.MethodNotAllowed, stream.StatusCode);
        Assert.Single(calls);
    }

    [Fact]
    public async Task A_lease_served_over_HTTP_keeps_its_request_context()
    {
        await using var bridge = new TrexControlBridge([new ControlTool("where", "Where", new { }, [], (_, _) =>
            Task.FromResult<object?>(new { project = TrexControlBridge.CallContext?.Project }))], () => new ControlPermissions(true, true, true));
        var lease = bridge.Lease(new ControlContext("/projects/a", () => new ControlPermissions(true, true, true), () => false));
        var spec = bridge.HttpSpec(lease)!;
        using var http = new HttpClient();
        using var call = await http.SendAsync(Post(spec.Url!, """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"where","arguments":{}}}""",
            spec.SecretEnvironment[spec.BearerEnvironmentVariable!]));
        Assert.Contains("/projects/a", await call.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Codex_reads_the_server_names_in_its_own_configuration()
    {
        const string toml = """
            model = "gpt"
            [mcp_servers.canva]
            url = "https://x"
            [mcp_servers.runway.env]
            A = "b"
            [mcp_servers."with space"]
            command = "x"
            [mcp_servers.runway]
            command = "y"
            [other]
            """;
        Assert.Equal(["canva", "runway", "with space"], CodexAdapter.ConfiguredServers(toml));
    }

    [Fact]
    public void A_Spino_run_in_Codex_leaves_the_persons_own_servers_apps_and_plugins_off()
    {
        var invocation = new AgentInvocation
        {
            Prompt = "x", WorkingDirectory = Path.GetTempPath(), OnlySuppliedTools = true,
            McpServers = [new McpServerSpec("spino", "", [], new Dictionary<string, string> { ["T"] = "v" }, "http://127.0.0.1:5/mcp", "T") { ToolsPreApproved = true }],
        };
        var own = new CodexAdapter.CodexOwnTools(["canva", "spino", "with space"], new HashSet<string> { "apps" });
        var args = string.Join(" ", CodexAdapter.BuildArguments(invocation, "out.txt", own));
        Assert.Contains("mcp_servers.canva.enabled=false", args);
        Assert.DoesNotContain("mcp_servers.spino.enabled", args);
        Assert.DoesNotContain("with space", args);
        Assert.Contains("features.apps=false", args);
        Assert.DoesNotContain("features.plugins", args);
        Assert.Contains("mcp_servers.spino.url=", args);

        var normal = string.Join(" ", CodexAdapter.BuildArguments(invocation with { OnlySuppliedTools = false }, "out.txt", own));
        Assert.DoesNotContain("enabled=false", normal);
        Assert.DoesNotContain("features.apps", normal);
    }
}
