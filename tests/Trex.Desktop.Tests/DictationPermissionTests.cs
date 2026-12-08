using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Spec item 8: recorded audio sat in a predictable temp folder readable by any other account on a shared machine.
/// </summary>
public sealed class DictationPermissionTests
{
    [Fact]
    public void Recorded_audio_is_created_for_this_account_only()
    {
        if (OperatingSystem.IsWindows()) return; // Windows keeps the user's own ACL instead of a POSIX mode
        var folder = Path.Combine(Path.GetTempPath(), "trex-dictation-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            FfmpegWhisperDictation.CreatePrivateFolder(folder);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));

            var segment = Path.Combine(folder, "part0.wav");
            FfmpegWhisperDictation.CreatePrivateFile(segment);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(segment));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
