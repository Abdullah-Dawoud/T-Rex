using System.Net.Sockets;
using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// The bundled model viewer is a page from one folder that has to read the one model the person opened, which lives wherever it lives.
/// The server serves that short list of named files beside the folder, at its own random route, and nothing else outside the folder.
/// </summary>
public sealed class PreviewServerFileTests
{
    private static async Task<(string Head, byte[] Body)> RequestAsync(LocalWebServer server, string path)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\n\r\n"));
        using var all = new MemoryStream();
        await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(20));
        var bytes = all.ToArray();
        var split = bytes.AsSpan().IndexOf("\r\n\r\n"u8);
        return (Encoding.ASCII.GetString(bytes, 0, split), bytes[(split + 4)..]);
    }

    [Fact]
    public async Task A_listed_file_is_served_beside_the_folder_and_nothing_else_outside_it_is()
    {
        var root = Directory.CreateTempSubdirectory("trex-viewer-root-").FullName;
        var outside = Directory.CreateTempSubdirectory("trex-viewer-model-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "index.html"), "<!doctype html><title>viewer</title>");
            var model = Path.Combine(outside, "part.stl");
            var bytes = new byte[4096];
            new Random(11).NextBytes(bytes);
            File.WriteAllBytes(model, bytes);
            File.WriteAllText(Path.Combine(outside, "not-listed.stl"), "no");

            await using var server = LocalWebServer.StartWithFiles(root, [model]);

            var page = await RequestAsync(server, server.UrlFor("index.html").PathAndQuery);
            Assert.StartsWith("HTTP/1.1 200 OK", page.Head, StringComparison.Ordinal);
            Assert.Contains("viewer", Encoding.UTF8.GetString(page.Body), StringComparison.Ordinal);

            var served = await RequestAsync(server, server.UrlForFile(0).PathAndQuery);
            Assert.StartsWith("HTTP/1.1 200 OK", served.Head, StringComparison.Ordinal);
            Assert.Equal(bytes, served.Body);

            var listed = server.UrlForFile(0).PathAndQuery;
            foreach (var other in new[]
            {
                listed.Replace("/model/0", "/model/1", StringComparison.Ordinal),
                listed.Replace("/model/0", "/model/../not-listed", StringComparison.Ordinal),
                listed.Replace("/model/0", "/model/0x", StringComparison.Ordinal)
            })
            {
                var refused = await RequestAsync(server, other);
                Assert.StartsWith("HTTP/1.1 404", refused.Head, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void The_list_is_checked_once_when_the_server_starts()
    {
        var root = Directory.CreateTempSubdirectory("trex-viewer-root-").FullName;
        try
        {
            Assert.ThrowsAny<Exception>(() => LocalWebServer.StartWithFiles(root, [Path.Combine(root, "missing.stl")]));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalWebServer.StartWithFiles(root, []));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalWebServer.StartWithFiles(root, Enumerable.Range(0, 9).Select(i => Path.Combine(root, $"m{i}.stl")).ToArray()));
        }
        finally { Directory.Delete(root, true); }
    }
}
