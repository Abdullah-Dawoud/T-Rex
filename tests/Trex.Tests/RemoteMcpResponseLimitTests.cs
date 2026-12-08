using System.Net;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// A hosted server is read with the same limit as a local one: a reply larger than the limit is not buffered, and the failure says so instead of
/// filling memory with whatever the service decided to send.
/// </summary>
public sealed class RemoteMcpResponseLimitTests
{
    [Fact]
    public async Task A_remote_reply_larger_than_the_limit_is_stopped_with_a_clear_failure()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"pad\":\"" + new string('x', 3 * 1024 * 1024) + "\"}}";
        var serving = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                using var writer = new StreamWriter(context.Response.OutputStream);
                await writer.WriteAsync(body);
            }
        });

        var previous = McpProbe.MaximumResponseSize;
        McpProbe.MaximumResponseSize = 64 * 1024;
        try
        {
            using var sandbox = new Sandbox("remote-mcp-limit");
            var spec = new McpServerSpec("remote-big", "", [], new Dictionary<string, string>(), $"http://127.0.0.1:{port}/");
            var error = await Assert.ThrowsAsync<McpResponseTooLargeException>(
                () => McpSession.OpenAsync(sandbox.Platform, new ProcessRunner(sandbox.Platform), spec, CancellationToken.None));
            Assert.Contains("stopped reading", error.Message);
        }
        finally
        {
            McpProbe.MaximumResponseSize = previous;
            listener.Stop();
            await Task.WhenAny(serving, Task.Delay(TimeSpan.FromSeconds(5)));
        }
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
