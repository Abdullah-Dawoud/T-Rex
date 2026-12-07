using System.Net;
using System.Net.Sockets;
using Trex.Core.Agents;

namespace Trex.Tests;

// Work order item 124: the reachability check blocked a thread on a synchronous TCP connect wait.
public sealed class OpenCodeEndpointAsyncTests
{
    private static string Config(Sandbox sandbox, int port)
    {
        var config = Path.Combine(sandbox.Root, "opencode.json");
        File.WriteAllText(config, $$"""{ "provider": { "gateway": { "options": { "baseURL": "http://127.0.0.1:{{port}}/v1" } } } }""");
        return config;
    }

    [Fact]
    public async Task The_check_awaits_the_connection_and_still_reports_reachability()
    {
        using var sandbox = new Sandbox("opencode-endpoint-async");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            Assert.Equal("", await OpenCodeAdapter.EndpointProblemAsync("gateway/model", [Config(sandbox, port)], CancellationToken.None));
        }
        finally { listener.Stop(); }

        var down = await OpenCodeAdapter.EndpointProblemAsync("gateway/model", [Config(sandbox, port)], CancellationToken.None);
        Assert.Contains("not reachable", down);
    }

    [Fact]
    public async Task A_slow_endpoint_does_not_hold_the_calling_thread()
    {
        using var sandbox = new Sandbox("opencode-endpoint-slow");
        var release = new TaskCompletionSource<bool>();
        var check = OpenCodeAdapter.EndpointProblemAsync("gateway/model", [Config(sandbox, 9)], CancellationToken.None, (_, _) => release.Task);

        Assert.False(check.IsCompleted); // the caller got control back while the connection is pending
        release.SetResult(true);
        Assert.Equal("", await check);
    }
}
