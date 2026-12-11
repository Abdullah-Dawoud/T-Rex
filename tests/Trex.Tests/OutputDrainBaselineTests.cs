using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// The drain's quiet window is measured from the exit, not from the last byte a pump observed. A run that prints late and exits is not a
/// run whose output is missing: on a loaded machine the pumps lose that race, and the window used to start already expired.
/// </summary>
public sealed class OutputDrainBaselineTests
{
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string Encoded(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    [Fact]
    public async Task A_run_that_prints_late_and_exits_keeps_its_output_and_is_not_incomplete()
    {
        using var box = new Sandbox("drain-baseline");
        var result = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest
        {
            FileName = OperatingSystem.IsWindows() ? PowerShell : "/bin/sh",
            Arguments = OperatingSystem.IsWindows()
                ? ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("Start-Sleep -Milliseconds 700; [Console]::Out.Write(\"a`nb`nc`n\")")]
                : ["-c", "sleep 0.7; printf 'a\\nb\\nc\\n'"],
            WorkingDirectory = box.Project,
            Environment = box.Platform.ChildEnvironment(),
        });
        Assert.Equal("a\nb\nc", result.Stdout.TrimEnd());
        Assert.False(result.StreamsIncomplete);
    }
}
