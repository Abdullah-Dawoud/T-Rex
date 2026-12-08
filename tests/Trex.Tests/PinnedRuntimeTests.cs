using System.Net;
using System.Text;
using Trex.Core.Connections;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// What T-Rex downloads for a runtime is checked against a hash before anything is extracted or run. Node.js is pinned inside T-Rex, so the
/// release cannot be swapped at the source; uv has no hash of its own yet and is refused when the checksum published with it cannot be read.
/// </summary>
public sealed class PinnedRuntimeTests
{
    private sealed class PayloadHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private static DependencyInstaller Installer(Sandbox box, byte[] payload) =>
        new(box.Platform, new ArtifactDownloader(new HttpClient(new PayloadHandler(payload))));

    [Fact]
    public void Every_platform_T_Rex_installs_Node_on_has_a_pinned_release_and_a_hash()
    {
        Assert.NotEmpty(PinnedRuntimes.NodePlatforms);
        foreach (var (os, architecture) in PinnedRuntimes.NodePlatforms)
        {
            var (url, sha, top) = PinnedRuntimes.Node(os, architecture);
            Assert.Matches("^[0-9a-f]{64}$", sha);
            Assert.Equal("https", url.Scheme);
            Assert.Equal("nodejs.org", url.Host);
            Assert.StartsWith($"node-{PinnedRuntimes.NodeVersion}-", top);
            Assert.Contains("/" + top + ".", url.AbsolutePath);
            Assert.Contains(architecture, top);
            Assert.True(url.AbsolutePath.EndsWith(".tar.gz", StringComparison.Ordinal) || url.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(OsKind.Windows, "x86")]
    [InlineData(OsKind.Linux, "arm")]
    public void A_platform_with_no_pinned_Node_release_is_refused_in_words_the_user_can_act_on(OsKind os, string architecture)
    {
        var error = Assert.Throws<InstallFailedException>(() => PinnedRuntimes.Node(os, architecture));
        Assert.Contains("no verified Node.js", error.Message);
        Assert.Contains("nodejs.org", error.Message);
        Assert.Contains(architecture, error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!DOCTYPE html><html><body>404: Not Found</body></html>")]
    [InlineData("abc123")]
    public void A_uv_release_without_a_readable_published_checksum_is_refused(string text)
    {
        var error = Assert.Throws<InstallFailedException>(() => PinnedRuntimes.PublishedHash(text, "uv-x86_64-unknown-linux-gnu.tar.gz"));
        Assert.Contains("stopped before installing", error.Message);
    }

    [Fact]
    public void A_published_uv_checksum_is_read_from_the_file()
    {
        var sha = new string('b', 64);
        Assert.Equal(sha, PinnedRuntimes.PublishedHash(sha + "\n", "uv-x86_64-unknown-linux-gnu.tar.gz"));
        Assert.Equal(sha, PinnedRuntimes.PublishedHash(sha + "  uv-x86_64-unknown-linux-gnu.tar.gz\n", "uv-x86_64-unknown-linux-gnu.tar.gz"));
    }

    [Fact]
    public async Task An_archive_that_does_not_match_the_pinned_hash_is_refused_before_anything_is_extracted()
    {
        using var box = new Sandbox("pinned-runtime-mismatch");
        var (url, sha, _) = PinnedRuntimes.Node(OsKind.Linux, "x64");
        var installer = Installer(box, Encoding.UTF8.GetBytes("not the Node.js archive that hash belongs to"));
        var group = new DownloadGroup("runtime-node-mismatch", "Node.js", "Runtime installation", IsOwner: false, Staged: true);

        var error = await Assert.ThrowsAsync<ChecksumMismatchException>(() =>
            installer.FetchVerifiedAsync("node", "runtime-node-mismatch", "Node.js", url, sha, group, null, null, CancellationToken.None));

        Assert.Contains("Nothing was installed", error.Message);
        Assert.False(Directory.Exists(Path.Combine(installer.RuntimesRoot, "node")), "nothing may be extracted from an archive that failed its hash");
        var cached = Path.Combine(installer.RuntimesRoot, ".downloads", "node", sha);
        Assert.True(!Directory.Exists(cached) || !Directory.EnumerateFiles(cached).Any(), "the archive that failed its hash must not be kept");
    }

    [Fact]
    public async Task An_archive_that_matches_its_hash_is_kept_for_extraction()
    {
        using var box = new Sandbox("pinned-runtime-match");
        var payload = Encoding.UTF8.GetBytes("stand-in archive bytes");
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
        var installer = Installer(box, payload);
        var group = new DownloadGroup("runtime-node-match", "Node.js", "Runtime installation", IsOwner: false, Staged: true);

        var archive = await installer.FetchVerifiedAsync("node", "runtime-node-match", "Node.js",
            new Uri("https://nodejs.org/dist/v0.0.0/node-v0.0.0-linux-x64.tar.gz"), sha, group, null, null, CancellationToken.None);

        Assert.True(File.Exists(archive));
        Assert.Equal(sha, await UpdateService.HashFileAsync(archive, CancellationToken.None));
    }
}
