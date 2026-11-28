using System.Net;
using System.Net.Sockets;
using Trex.Core.Runtime;
using Xunit;

namespace Trex.Tests;

public sealed class TrexLocalPreviewDiscoveryTests
{
    [Fact]
    public void Only_recorded_loopback_addresses_become_bounded_candidates()
    {
        var output = "Local: http://localhost:5173/game?token=secret#anchor\nhttp://127.0.0.1:8080/ http://[::1]:9000/ https://example.com/ http://localhost.evil.invalid/";
        var urls = LocalPreviewDiscovery.Candidates(output);
        Assert.Equal(3, urls.Count);
        Assert.All(urls, uri => { Assert.True(uri.IsLoopback); Assert.Empty(uri.Query); Assert.Empty(uri.Fragment); Assert.Empty(uri.UserInfo); });
        Assert.Equal("http://localhost:5173/game", urls[0].AbsoluteUri);
        Assert.Empty(LocalPreviewDiscovery.Candidates("http://localhost@evil.invalid/ http://127.0.0.1.evil.invalid/ http://192.168.0.1/"));
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(302, false)]
    [InlineData(405, false)]
    [InlineData(500, false)]
    public async Task Real_local_http_probe_checks_status_without_fetching_page_or_following_redirect(int status, bool expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var uri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/app");
        var serve = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            Assert.Equal("HEAD /app HTTP/1.1", await reader.ReadLineAsync());
            var lines = new List<string>(); string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync())) lines.Add(line);
            Assert.DoesNotContain(lines, line => line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));
            var bytes = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Fixture\r\nLocation: https://example.invalid/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(bytes);
        });
        Assert.Equal(expected, await LocalPreviewDiscovery.VerifyAsync(uri));
        await serve.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Remote_and_credential_addresses_are_rejected_before_any_request()
    {
        Assert.False(await LocalPreviewDiscovery.VerifyAsync(new Uri("https://example.invalid/")));
        Assert.False(await LocalPreviewDiscovery.VerifyAsync(new Uri("http://secret@localhost:1234/")));
        Assert.False(await LocalPreviewDiscovery.VerifyAsync(new Uri("file:///C:/secret.txt")));
    }
}
