using Trex.Core;

namespace Trex.Tests;

public sealed class JsonWriteRetryTests
{
    private sealed record Payload(string Value);

    [Fact]
    public void A_replace_that_is_briefly_denied_still_saves()
    {
        var root = Path.Combine(Path.GetTempPath(), "json-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "session.json");
        try
        {
            Json.WriteFile(path, new Payload("before"));
            // Hold the destination open the way a scanner or indexer would, then let go shortly after.
            var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            var release = Task.Run(async () => { await Task.Delay(80); held.Dispose(); });
            Json.WriteFile(path, new Payload("after"));
            release.Wait();
            Assert.Equal("after", Json.ReadFile<Payload>(path)!.Value);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_lasting_denial_still_throws_and_leaves_the_original_untouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "json-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "session.json");
        try
        {
            Json.WriteFile(path, new Payload("original"));
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            if (!OperatingSystem.IsWindows()) return; // Other systems replace an open file without a denial.
            Assert.ThrowsAny<Exception>(() => Json.WriteFile(path, new Payload("never saved")));
            held.Dispose();
            Assert.Equal("original", Json.ReadFile<Payload>(path)!.Value);
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
