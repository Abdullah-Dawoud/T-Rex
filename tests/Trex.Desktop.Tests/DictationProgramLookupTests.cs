using Xunit;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Tests;

/// <summary>Dictation finds its tools through the platform lookup (login-shell PATH and install locations), not the process PATH alone.</summary>
public sealed class DictationProgramLookupTests
{
    [Fact]
    public void A_tool_outside_the_process_PATH_is_found_through_the_platform_lookup()
    {
        const string name = "trex-dictation-lookup-placeholder";
        var installed = Path.Combine(Path.GetTempPath(), "trex-install-location-placeholder", name);
        Assert.Null(FfmpegWhisperDictation.FindProgram(name));
        var previous = FfmpegWhisperDictation.Locator;
        FfmpegWhisperDictation.Locator = tool => tool == name ? installed : previous?.Invoke(tool);
        try { Assert.Equal(installed, FfmpegWhisperDictation.FindProgram(name)); }
        finally { FfmpegWhisperDictation.Locator = previous; }
    }

    [Fact]
    public void A_failing_platform_lookup_falls_back_to_the_PATH_scan()
    {
        var previous = FfmpegWhisperDictation.Locator;
        FfmpegWhisperDictation.Locator = tool => tool == "trex-dictation-throwing-placeholder" ? throw new IOException("unreadable") : previous?.Invoke(tool);
        try { Assert.Null(FfmpegWhisperDictation.FindProgram("trex-dictation-throwing-placeholder")); }
        finally { FfmpegWhisperDictation.Locator = previous; }
    }
}
