using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// The drain's quiet window is measured from the exit, not from the last byte a pump observed. A run that prints late and exits is not a
/// run whose output is missing: on a loaded machine the pumps lose that race, and the window used to start already expired.
/// </summary>
public sealed class OutputDrainBaselineTests
{
    [Fact]
    public async Task A_run_that_prints_late_and_exits_keeps_its_output_and_is_not_incomplete()
    {
        using var box = new Sandbox("drain-baseline");
        var result = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest
        {
            FileName = "/bin/sh",
            Arguments = ["-c", "sleep 0.7; printf 'a\\nb\\nc\\n'"],
            WorkingDirectory = box.Project,
            Environment = box.Platform.ChildEnvironment(),
        });
        Assert.Equal("a\nb\nc", result.Stdout.TrimEnd());
        Assert.False(result.StreamsIncomplete);
    }
}
