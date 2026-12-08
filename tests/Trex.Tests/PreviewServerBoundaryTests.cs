using System.Net;
using System.Net.Sockets;
using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// The preview server is a loopback server for one project folder: nothing off this computer reaches it, no request reads a file outside the
/// folder (whatever form the path takes), a hidden file is never served, and a page that floods it is refused instead of answered.
/// </summary>
public sealed class PreviewServerBoundaryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-preview-boundary-").FullName;
    private string Site => Path.Combine(_root, "site");
    private string Outside => Path.Combine(_root, "outside");

    public PreviewServerBoundaryTests()
    {
        Directory.CreateDirectory(Site);
        File.WriteAllText(Path.Combine(Site, "index.html"), "<p>preview</p>");
        File.WriteAllText(Path.Combine(Site, ".env"), "API_KEY=not-for-the-browser");
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "secret.txt"), "outside the project");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>This run's route with its trailing slash: every project file lives under it.</summary>
    private static string Route(LocalWebServer server) => server.UrlFor("index.html").AbsolutePath[..^"index.html".Length];

    /// <summary>Sends the request line exactly as written: HttpClient would normalise ".." away before the server ever saw it.</summary>
    private static async Task<string> RawAsync(LocalWebServer server, string target)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        await using var stream = client.GetStream();
        var request = Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\n\r\n");
        await stream.WriteAsync(request);
        using var reader = new StreamReader(stream, Encoding.ASCII);
        return await reader.ReadToEndAsync();
    }

    private static string Status(string answer) => answer.Split('\n')[0];

    [Fact]
    public async Task The_socket_listens_on_loopback_only()
    {
        await using var server = LocalWebServer.Start(Site);
        Assert.Equal(IPAddress.Loopback, server.BoundAddress);
    }

    [Theory]
    [InlineData("../outside/secret.txt")]
    [InlineData("%2e%2e/outside/secret.txt")]
    [InlineData("%2E%2E%2Foutside%2Fsecret.txt")]
    [InlineData("..%2Foutside%2Fsecret.txt")]
    [InlineData("..%5Coutside%5Csecret.txt")]
    [InlineData("sub/../../outside/secret.txt")]
    public async Task A_path_that_climbs_out_of_the_project_is_not_served(string relative)
    {
        await using var server = LocalWebServer.Start(Site);
        var answer = await RawAsync(server, Route(server) + relative);
        Assert.Contains("404", Status(answer));
        Assert.DoesNotContain("outside the project", answer);
    }

    [Fact]
    public async Task A_path_above_the_project_is_treated_as_a_path_inside_it()
    {
        await using var server = LocalWebServer.Start(Site);
        var answer = await RawAsync(server, Route(server) + Uri.EscapeDataString(Path.Combine(Outside, "secret.txt")));
        Assert.Contains("404", Status(answer));
        Assert.DoesNotContain("outside the project", answer);
    }

    [Fact]
    public async Task A_hidden_file_in_the_project_is_not_served()
    {
        await using var server = LocalWebServer.Start(Site);
        var answer = await RawAsync(server, Route(server) + ".env");
        Assert.Contains("404", Status(answer));
        Assert.DoesNotContain("not-for-the-browser", answer);
    }

    [Fact]
    public async Task A_flood_of_requests_is_refused_instead_of_answered()
    {
        await using var server = LocalWebServer.Start(Site);
        server.MaxRequestsPerWindow = 5;
        var answers = new List<string>();
        for (var index = 0; index < 12; index++) answers.Add(Status(await RawAsync(server, Route(server) + "index.html")));
        Assert.Contains(answers, answer => answer.Contains("200"));
        Assert.Contains(answers, answer => answer.Contains("429"));
        Assert.Equal(5, answers.Count(answer => answer.Contains("200")));
    }

    [Fact]
    public async Task The_server_stops_answering_when_its_session_closes()
    {
        var server = LocalWebServer.Start(Site);
        var port = server.Port;
        Assert.Contains("200", Status(await RawAsync(server, Route(server) + "index.html")));
        await server.DisposeAsync();
        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await client.ConnectAsync(IPAddress.Loopback, port));
    }
}
