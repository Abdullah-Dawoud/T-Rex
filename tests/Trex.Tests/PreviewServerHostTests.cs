using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// The preview server answers only the address it was opened under, and serves project files only under this run's random route: any page on this
/// computer can reach a loopback port, and a name that resolves to 127.0.0.1 (DNS rebinding) makes the browser send that name instead.
/// </summary>
public sealed class PreviewServerHostTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-preview-host-").FullName;
    private string Site => Path.Combine(_root, "site");
    private string Outside => Path.Combine(_root, "outside");

    public PreviewServerHostTests()
    {
        Directory.CreateDirectory(Site);
        File.WriteAllText(Path.Combine(Site, "index.html"), "<p>preview</p>");
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "secret.txt"), "outside the project");
    }

    public void Dispose()
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(Site))
        {
            FileSystemInfo info = Directory.Exists(entry) ? new DirectoryInfo(entry) : new FileInfo(entry);
            if (info.LinkTarget is not null) info.Delete();
        }
        Directory.Delete(_root, recursive: true);
    }

    private static async Task<HttpResponseMessage> GetAsync(LocalWebServer server, Uri uri, string? host)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (host is not null) request.Headers.Host = host;
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task The_address_this_server_was_opened_under_is_served()
    {
        await using var server = LocalWebServer.Start(Site);
        var page = await GetAsync(server, server.UrlFor("index.html"), $"127.0.0.1:{server.Port}");
        Assert.Equal(System.Net.HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("preview", await page.Content.ReadAsStringAsync());
    }

    // 421 is deliberate, not a stand-in for 403: the request was aimed at a server name this listener is not, and 421 is the status for that. A
    // later reviewer should not "fix" these to 403 to match an audit note; what matters is that the refusal happens before any file is read.
    [Theory]
    [InlineData("evil.example")]
    [InlineData("localhost")]
    [InlineData("127.0.0.1.evil.example")]
    public async Task A_request_that_names_another_site_is_refused_before_a_file_is_read(string host)
    {
        await using var server = LocalWebServer.Start(Site);
        var answer = await GetAsync(server, server.UrlFor("index.html"), host);
        Assert.Equal((System.Net.HttpStatusCode)421, answer.StatusCode);
        Assert.DoesNotContain("preview", await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_request_without_a_host_header_is_refused()
    {
        await using var server = LocalWebServer.Start(Site);
        // HTTP/1.0 has no Host header: the client sends none, and nothing is served.
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, server.Port);
        await using var stream = client.GetStream();
        var request = System.Text.Encoding.ASCII.GetBytes($"GET {server.UrlFor("index.html").AbsolutePath} HTTP/1.0\r\n\r\n");
        await stream.WriteAsync(request);
        using var reader = new StreamReader(stream);
        var answer = await reader.ReadToEndAsync();
        Assert.Contains("421", answer);
        Assert.DoesNotContain("preview", answer);
    }

    [Fact]
    public async Task Project_files_are_not_served_without_this_runs_route()
    {
        await using var server = LocalWebServer.Start(Site);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await GetAsync(server, new Uri(server.BaseUri, "index.html"), $"127.0.0.1:{server.Port}")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await GetAsync(server, server.BaseUri, $"127.0.0.1:{server.Port}")).StatusCode);
    }

    [Fact]
    public void A_link_inside_the_project_is_not_allowed_by_the_preview_policy()
    {
        // Windows lets only an administrator or Developer Mode create a file symbolic link. Without that right the same escape is made
        // with a directory junction, which any user may create: a folder inside the site that leads outside it.
        var linked = Path.Combine(Site, "notes.txt");
        try { File.CreateSymbolicLink(linked, Path.Combine(Outside, "secret.txt")); }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            var junction = Path.Combine(Site, "linked");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", junction, Outside])
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
                mklink.WaitForExit(10_000);
            linked = Path.Combine(junction, "secret.txt");
        }
        Assert.False(PreviewPolicy.IsAllowed(new Uri(linked), Site));
        Assert.True(PreviewPolicy.IsAllowed(new Uri(Path.Combine(Site, "index.html")), Site));
        Assert.False(PreviewPolicy.IsAllowed(new Uri(Path.Combine(Outside, "secret.txt")), Site));
    }
}
