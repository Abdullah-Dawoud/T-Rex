using Trex.Core.Updates;

namespace Trex.Tests;

public sealed class TrexReviewUpdateTests
{
    [Fact]
    public async Task Review_channel_never_contacts_legacy_feed_or_downloads_forged_update()
    {
        using var sandbox = new Sandbox("trex-update-gate");
        using var http = new HttpClient(new RejectNetwork());
        var updates = new UpdateService(sandbox.Platform, http: http, releaseUpdatesEnabled: false);
        var info = await updates.CheckAsync(CancellationToken.None);
        Assert.False(info.Available);
        Assert.Contains("disabled", info.Message);
        var asset = new ReleaseAsset("legacy.zip", new Uri("https://example.invalid/legacy.zip"), 10);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updates.DownloadAsync(info with { Available = true, Package = asset, Checksums = asset }, null, CancellationToken.None));
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Review must not contact legacy feed.");
    }
}

