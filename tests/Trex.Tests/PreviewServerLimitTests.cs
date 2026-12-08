using System.Net.Sockets;
using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 42: the preview server read every requested project file whole into memory, even for HEAD, with no size cap and no
/// limit on connections. HEAD now answers from the length, GET streams, a file above the cap gets 413, and connections are bounded.
/// </summary>
public sealed class PreviewServerLimitTests
{
    /// <summary>A raw request as a browser sends it: the address this server was opened under, and a path under this run's route.</summary>
    private static async Task<(string Head, byte[] Body)> RequestAsync(LocalWebServer server, string method, string relativePath)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var stream = client.GetStream();
        var path = server.UrlFor(relativePath).PathAndQuery;
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\n\r\n"));
        using var all = new MemoryStream();
        await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(20));
        var bytes = all.ToArray();
        var split = bytes.AsSpan().IndexOf("\r\n\r\n"u8);
        return (Encoding.ASCII.GetString(bytes, 0, split), bytes[(split + 4)..]);
    }

    [Fact]
    public async Task Head_answers_from_the_length_get_streams_the_file_and_a_file_above_the_cap_gets_413()
    {
        var root = Directory.CreateTempSubdirectory("trex-preview-limit-").FullName;
        try
        {
            var data = new byte[3 * 1024 * 1024 + 17];
            new Random(7).NextBytes(data);
            File.WriteAllBytes(Path.Combine(root, "asset.bin"), data);
            await using var server = LocalWebServer.Start(root);

            var (head, body) = await RequestAsync(server, "HEAD", "asset.bin");
            Assert.StartsWith("HTTP/1.1 200 OK", head, StringComparison.Ordinal);
            Assert.Contains($"Content-Length: {data.Length}", head, StringComparison.Ordinal);
            Assert.Empty(body);

            var (getHead, content) = await RequestAsync(server, "GET", "asset.bin");
            Assert.StartsWith("HTTP/1.1 200 OK", getHead, StringComparison.Ordinal);
            Assert.Equal(data, content);

            server.MaxFileBytes = 1024 * 1024;
            var (tooLarge, explanation) = await RequestAsync(server, "GET", "asset.bin");
            Assert.StartsWith("HTTP/1.1 413", tooLarge, StringComparison.Ordinal);
            Assert.Contains("The preview serves files up to 1 MB", Encoding.UTF8.GetString(explanation), StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_burst_of_connections_is_bounded()
    {
        var root = Directory.CreateTempSubdirectory("trex-preview-burst-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "index.html"), "<p>ok</p>");
            await using var server = LocalWebServer.Start(root);
            server.MaxClients = 2;
            // Two connections that never send a request occupy the two handlers.
            using var first = new TcpClient();
            using var second = new TcpClient();
            await first.ConnectAsync("127.0.0.1", server.Port);
            await second.ConnectAsync("127.0.0.1", server.Port);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (server.ActiveClients < 2 && DateTime.UtcNow < deadline) await Task.Delay(20);
            Assert.Equal(2, server.ActiveClients);

            // A third request waits: it is not accepted while two handlers are busy, so no third handler exists.
            var third = RequestAsync(server, "GET", "index.html");
            await Task.Delay(500);
            Assert.False(third.IsCompleted);
            Assert.Equal(2, server.ActiveClients);

            // Once a handler ends, the waiting request is served.
            first.Dispose();
            var (ok, page) = await third.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.StartsWith("HTTP/1.1 200 OK", ok, StringComparison.Ordinal);
            Assert.Equal("<p>ok</p>", Encoding.UTF8.GetString(page));
        }
        finally { Directory.Delete(root, true); }
    }
}
