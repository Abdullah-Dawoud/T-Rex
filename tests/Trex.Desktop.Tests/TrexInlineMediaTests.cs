using System.Security.Cryptography;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexInlineMediaTests
{
    [Fact]
    public async Task Concurrent_previews_publish_one_complete_immutable_document()
    {
        var folder=Path.Combine(Path.GetTempPath(),"trex-player-document-"+Guid.NewGuid().ToString("N"));
        var file=Path.Combine(folder,"document.html"); var html=InlineVideoPlayer.Document(new Uri("C:/media/video.mp4"));
        await Task.WhenAll(Enumerable.Range(0,16).Select(_=>InlineVideoPlayer.SaveDocumentAsync(folder,file,html,TestContext.Current.CancellationToken)));
        Assert.Equal(html,await File.ReadAllTextAsync(file,TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(folder));
        await Assert.ThrowsAsync<InvalidDataException>(()=>InlineVideoPlayer.SaveDocumentAsync(folder,file,html+"changed",TestContext.Current.CancellationToken));
    }
    [Fact]
    public void Player_document_uses_native_controls_and_denies_network()
    {
        var html = InlineVideoPlayer.Document(new Uri("C:/local media/video & example.mp4"));
        Assert.Contains("<video controls playsinline", html);
        Assert.Contains("preload=\"metadata\"", html); Assert.Contains("connect-src 'none'", html);
        Assert.Contains("media-src 'self' file:", html); Assert.DoesNotContain("http://", html);
        Assert.Contains("getVideoPlaybackQuality", html); Assert.Contains("v.volume=.35", html);
        Assert.Throws<ArgumentException>(() => InlineVideoPlayer.Document(new Uri("https://example.com/movie.mp4")));
        Assert.Throws<ArgumentException>(() => InlineVideoPlayer.Document(new Uri("C:/local/image.svg")));
    }

    [Fact]
    public async Task Video_identity_is_checked_off_thread_and_retained_source_cannot_change()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-player-identity-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "identity-only-fixture.mp4"); var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        await File.WriteAllBytesAsync(path, bytes); var hash = Convert.ToHexString(SHA256.HashData(bytes));
        using (var verified = await InlineVideoPlayer.OpenVerifiedAsync(path, hash, default))
        {
            Assert.Equal(bytes.Length, verified.Length);
            if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => { using var write = File.OpenWrite(path); });
        }
        await File.WriteAllTextAsync(path, "a different retained movie");
        await Assert.ThrowsAsync<InvalidDataException>(() => InlineVideoPlayer.OpenVerifiedAsync(path, hash, default));
    }

    [Fact]
    public async Task Audio_identity_is_verified_and_mutated_source_is_refused()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-player-audio-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "narration.wav");
        var bytes = Enumerable.Range(0, 256).Select(i => (byte)(255 - i)).ToArray();
        await File.WriteAllBytesAsync(path, bytes);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        using (var verified = await InlineVideoPlayer.OpenVerifiedAsync(path, hash, default))
            Assert.Equal(bytes.Length, verified.Length);
        await File.WriteAllTextAsync(path, "changed narration");
        await Assert.ThrowsAsync<InvalidDataException>(() => InlineVideoPlayer.OpenVerifiedAsync(path, hash, default));
    }

    [Fact]
    public async Task Cancelled_player_does_not_retain_a_source_lock()
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-player-cancel-" + Guid.NewGuid().ToString("N") + ".mp4");
        await File.WriteAllBytesAsync(path, new byte[64]); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InlineVideoPlayer.OpenVerifiedAsync(path, new string('0', 64), cancel.Token));
        using var writable = File.OpenWrite(path); Assert.True(writable.CanWrite);
    }
}
