using System.Diagnostics;
using System.Runtime.CompilerServices;
using Trex.Core.Runtime;

namespace Trex.Tests;

// Work order item 111: the timeout path closed the containment job and then walked the whole process tree anyway.
public sealed class TimeoutKillPathTests
{
    [WindowsFact]
    public async Task A_timed_out_contained_child_is_stopped_without_a_tree_walk()
    {
        using var box = new Sandbox("timeout-kill-path");
        var walks = new StrongBox<int>();
        ProcessRunner.TreeWalks.Value = walks;
        var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var request = new ProcessRequest
        {
            FileName = powerShell, WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(3),
            Arguments = ["-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60"],
        };
        var clock = Stopwatch.StartNew();
        var result = await new ProcessRunner(box.Platform).RunAsync(request).WaitAsync(TimeSpan.FromSeconds(30));
        clock.Stop();

        Assert.Equal(ProcessOutcome.TimedOut, result.Outcome);
        Assert.Equal(0, walks.Value);
        // The kill itself is immediate; the run ends shortly after its 3-second deadline instead of waiting for the 60-second sleep.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"Timed-out run took {clock.Elapsed}.");
    }
}
