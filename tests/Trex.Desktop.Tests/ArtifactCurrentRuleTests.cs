using System.Security.Cryptography;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Whether the version on screen is the file: decided from the bytes, never from a timestamp. A copied file keeps its old time and a touched
/// file gets a new one without changing a byte, so the saved version's time says nothing about the content. This is the rule the Final badge
/// reads for a chat that was saved and reopened, where the delivery record could disagree with the file.
/// </summary>
public sealed class ArtifactCurrentRuleTests
{
    [Fact]
    public async Task Identical_bytes_are_current_even_when_the_saved_version_carries_an_older_time()
    {
        var directory = Path.Combine(Path.GetTempPath(), "trex-current-rule-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "note.txt");
        await File.WriteAllTextAsync(file, "Validated final output");
        var bytes = new FileInfo(file).Length;
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));
        // The saved version is hours older than the file on disk and holds the same content: a copy that kept its time.
        var version = new ArtifactPreviewVersion(file, DateTime.UtcNow.AddHours(-3), bytes, digest);
        Assert.True(await ArtifactPreviewCache.SameContentAsync(file, version, CancellationToken.None));
    }

    [Fact]
    public async Task Changed_bytes_are_not_current_and_a_file_that_cannot_be_read_is_not_current()
    {
        var directory = Path.Combine(Path.GetTempPath(), "trex-current-rule-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "note.txt");
        await File.WriteAllTextAsync(file, "Validated final output");
        var saved = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));
        var bytes = new FileInfo(file).Length;
        var version = new ArtifactPreviewVersion(file, DateTime.UtcNow, bytes, saved);

        // Same length, different content: the newest snapshot is not what the person is looking at.
        await File.WriteAllTextAsync(file, "Validated final outpuT");
        Assert.Equal(bytes, new FileInfo(file).Length);
        Assert.False(await ArtifactPreviewCache.SameContentAsync(file, version, CancellationToken.None));

        // A file that is gone cannot be shown, so it is never claimed as current.
        File.Delete(file);
        Assert.False(await ArtifactPreviewCache.SameContentAsync(file, version, CancellationToken.None));
    }
}
