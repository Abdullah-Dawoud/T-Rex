using System.Net;
using System.Text;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// The Autodesk bridge package is installed and run, so its checksum list must be signed: a host that serves both SHA256SUMS.txt and the package
/// cannot serve a matching pair, because the signature over the list is checked with the release key built into T-Rex.
/// </summary>
public sealed class BridgeChecksumSignatureTests
{
    private sealed class SumsHandler(string? signature) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('a', 64) + "  " + AutodeskBridgeInstaller.PackageName + "\n"),
                });
            if (signature is not null && path.EndsWith("/SHA256SUMS.txt.sig", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(signature)) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static AutodeskBridgeInstaller Installer(Sandbox box, string? signature) =>
        new(box.Platform, new ArtifactDownloader(new HttpClient(new SumsHandler(signature))));

    [Fact]
    public async Task A_release_without_a_signature_installs_nothing()
    {
        using var box = new Sandbox("bridge-no-signature");
        Environment.SetEnvironmentVariable("TREX_BRIDGE_PACKAGE", null);
        var error = await Assert.ThrowsAsync<InstallFailedException>(() => Installer(box, null).ResolveSourceAsync(default));
        Assert.Contains("SHA256SUMS.txt.sig", error.Message);
        Assert.Contains("Nothing was installed", error.Message);
    }

    [Fact]
    public async Task A_signature_that_does_not_verify_is_refused()
    {
        using var box = new Sandbox("bridge-bad-signature");
        Environment.SetEnvironmentVariable("TREX_BRIDGE_PACKAGE", null);
        var error = await Assert.ThrowsAsync<InstallFailedException>(() => Installer(box, "not-a-real-signature").ResolveSourceAsync(default));
        Assert.Contains("does not verify", error.Message);
        Assert.Contains(AutodeskBridgeInstaller.PackageName, error.Message);
    }
}
