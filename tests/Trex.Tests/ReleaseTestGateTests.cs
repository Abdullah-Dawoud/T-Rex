using System.Diagnostics;

namespace Trex.Tests;

/// <summary>
/// Work order item 4: the release build runs both test suites, the core tests and the desktop tests, and stops when either fails. The build
/// script runs for real with DOTNET_EXE pointing at a stand-in that records each call and fails the desktop test run; nothing is built.
/// </summary>
public sealed class ReleaseTestGateTests
{
    [ReleaseSigningTests.PowerShellFact]
    public void A_failing_desktop_test_suite_stops_the_release_build()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("trex-release-gate-").FullName;
        try
        {
            var log = Path.Combine(folder, "dotnet.log");
            var fake = Path.Combine(folder, "dotnet.cmd");
            // Records every call; "test" on the desktop suite fails, everything else succeeds.
            File.WriteAllText(fake, "@echo off\r\necho %*>>\"" + log + "\"\r\necho %* | findstr /C:\"Trex.Desktop.Tests\" | findstr /B /C:\"test \" >nul && exit /b 1\r\nexit /b 0\r\n");
            var output = Path.Combine(folder, "dist");
            var start = new ProcessStartInfo(ReleaseSigningTests.FindOnPath("pwsh.exe", "pwsh", "powershell.exe")!)
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                Path.Combine(ReleaseSigningTests.RepositoryRoot(), "tools", "build-release.ps1"), "-Output", output })
                start.ArgumentList.Add(argument);
            start.Environment["DOTNET_EXE"] = fake;
            using var process = Process.Start(start)!;
            var text = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("build-release.ps1"); }

            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("Tests failed in tests/Trex.Desktop.Tests", text.Result + errors.Result);
            var calls = File.ReadAllLines(log);
            Assert.Contains(calls, call => call.StartsWith("test ", StringComparison.Ordinal) && call.Contains("Trex.Tests", StringComparison.Ordinal) && !call.Contains("Desktop", StringComparison.Ordinal));
            Assert.Contains(calls, call => call.StartsWith("test ", StringComparison.Ordinal) && call.Contains("Trex.Desktop.Tests", StringComparison.Ordinal));
            // Nothing is published after the failed gate.
            Assert.DoesNotContain(calls, call => call.StartsWith("publish ", StringComparison.Ordinal));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
