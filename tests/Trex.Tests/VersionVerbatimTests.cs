using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The version a card shows must be the version the tool prints. A separator eaten anywhere in the path turns 1.19.6
/// into 119.6, which reads as a version that does not exist.
/// </summary>
public sealed class VersionVerbatimTests
{
    [Theory]
    [InlineData("1.19.6")]
    [InlineData("2.0")]
    [InlineData("1.2.3-beta.4")]
    [InlineData("1.2.3+build.5")]
    [InlineData("opencode 1.19.6")]
    [InlineData("v1.19.6")]
    public async Task The_card_shows_what_the_tool_printed(string printed)
    {
        var platform = PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-version-" + Guid.NewGuid().ToString("N")));
        // A program is a shell script on Unix and a batch file on Windows. Windows has no Unix file modes, and asking for one there threw
        // PlatformNotSupportedException before the adapter ever ran: the test failed on the platform it was meant to cover.
        var script = Path.Combine(Path.GetTempPath(), "opencode-" + Guid.NewGuid().ToString("N")[..8] + (OperatingSystem.IsWindows() ? ".cmd" : ""));
        if (OperatingSystem.IsWindows()) File.WriteAllText(script, "@echo off\r\necho " + printed + "\r\n");
        else
        {
            File.WriteAllText(script, "#!/bin/sh\necho '" + printed + "'\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Environment.SetEnvironmentVariable("TREX_OPENCODE_PATH", script);
        try
        {
            var adapter = new OpenCodeAdapter(new ProcessRunner(platform), platform);
            var detection = adapter.Detect(platform);
            var checked_ = await adapter.CheckHealthAsync(detection, CancellationToken.None);
            var expected = System.Text.RegularExpressions.Regex.Match(printed, @"\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.\-]+)?").Value;
            Assert.Equal(expected, checked_.Version);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TREX_OPENCODE_PATH", null);
            File.Delete(script);
        }
    }
}
