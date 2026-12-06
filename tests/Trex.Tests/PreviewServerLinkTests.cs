using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>Work order item 32: the loopback preview server serves no file through a link inside the project.</summary>
public sealed class PreviewServerLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-preview-links-").FullName;
    private string Site => Path.Combine(_root, "site");
    private string Outside => Path.Combine(_root, "outside");

    public PreviewServerLinkTests()
    {
        Directory.CreateDirectory(Site);
        File.WriteAllText(Path.Combine(Site, "index.html"), "<p>preview</p>");
        File.WriteAllText(Path.Combine(Site, "page.html"), "<p>page</p>");
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "private.txt"), "outside the project");
        File.WriteAllText(Path.Combine(Outside, "index.html"), "<p>outside</p>");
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

    [Fact]
    public async Task A_linked_folder_inside_the_project_returns_404_and_a_normal_file_still_serves()
    {
        OutsideReadLinkTests.LinkDirectory(Path.Combine(Site, "linked"), Outside);
        Assert.True(File.Exists(Path.Combine(Site, "linked", "private.txt")));
        await using var server = LocalWebServer.Start(Site);
        Assert.Null(server.Resolve("/linked/private.txt"));
        Assert.Null(server.Resolve("/linked/"));
        Assert.NotNull(server.Resolve("/page.html"));
        using var http = new HttpClient();
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(new Uri(server.BaseUri, "linked/private.txt"))).StatusCode);
        var page = await http.GetAsync(new Uri(server.BaseUri, "page.html"));
        Assert.True(page.IsSuccessStatusCode);
        Assert.Contains("page", await page.Content.ReadAsStringAsync());
    }

    [OutsideReadLinkTests.FileLinkFact]
    public async Task A_file_link_inside_the_project_is_not_served()
    {
        File.CreateSymbolicLink(Path.Combine(Site, "notes.txt"), Path.Combine(Outside, "private.txt"));
        await using var server = LocalWebServer.Start(Site);
        Assert.Null(server.Resolve("/notes.txt"));
    }
}
