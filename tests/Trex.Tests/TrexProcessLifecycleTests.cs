using System.Diagnostics;
using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

public sealed class TrexProcessLifecycleTests
{
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string Encoded(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    [Fact]
    public async Task Runner_shutdown_is_attributed_to_the_host()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("owned-shutdown");
        var runner = new ProcessRunner(box.Platform);
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = runner.RunAsync(new() { FileName = PowerShell, WorkingDirectory = box.Project,
            Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("Start-Sleep -Seconds 60")],
            OnStarted = process => started.TrySetResult(process.Pid) });
        var pid = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(pid, runner.StopAll());
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ProcessOutcome.Cancelled, result.Outcome);
        Assert.Equal("runner_shutdown", result.HostTermination);
        Assert.Empty(runner.OwnedProcessIds);
    }

    [Fact]
    public async Task PowerShell_reads_an_exact_unicode_workspace_path()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("literal-directory");
        var project = Path.Combine(box.Project, "ملفات [draft] & notes", "nested");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "fixture.txt"), "read-only");
        var runner = new ProcessRunner(box.Platform);
        var result = await runner.RunAsync(new() { FileName = PowerShell, WorkingDirectory = project,
            Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("$ProgressPreference='SilentlyContinue'; Get-ChildItem -LiteralPath ([Environment]::CurrentDirectory) | Select-Object -ExpandProperty Name")] });
        Assert.True(result.Succeeded);
        Assert.Equal("fixture.txt", result.Stdout.Trim());
        Assert.Empty(result.Stderr);
        Assert.Equal("read-only", File.ReadAllText(Path.Combine(project, "fixture.txt")));
    }

    [Fact]
    public async Task Unread_large_stdin_obeys_cancellation_and_releases_ownership()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("stdin-deadline");
        var runner = new ProcessRunner(box.Platform);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var result = await runner.RunAsync(new()
        {
            FileName = PowerShell, Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("Start-Sleep -Seconds 60")],
            WorkingDirectory = box.Project, StdinText = new string('x', 8 * 1024 * 1024), Timeout = TimeSpan.FromSeconds(30)
        }, cancel.Token).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ProcessOutcome.Cancelled, result.Outcome);
        Assert.Empty(runner.OwnedProcessIds);
    }

    [Fact]
    public async Task Exited_wrapper_cannot_leave_its_child_running_or_kill_an_unrelated_process()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("wrapper-child");
        var childCommand = Encoded("Start-Sleep -Seconds 60");
        var externalInfo = new ProcessStartInfo(PowerShell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", childCommand }) externalInfo.ArgumentList.Add(arg);
        using var unrelated = Process.Start(externalInfo)!;
        Process? childHandle = null;
        try
        {
            // Delay spawning until the wrapper is assigned to the owned Windows job.
            var script = "Start-Sleep -Milliseconds 150; $p = New-Object System.Diagnostics.ProcessStartInfo; " +
                "$p.FileName = $PSHOME + '\\powershell.exe'; $p.UseShellExecute = $false; $p.CreateNoWindow = $true; " +
                "$p.Arguments = '-NoProfile -NonInteractive -EncodedCommand " + childCommand + "'; " +
                "$child = [System.Diagnostics.Process]::Start($p); [Console]::WriteLine($child.Id.ToString() + ':' + $child.StartTime.ToUniversalTime().Ticks.ToString())";
            var runner = new ProcessRunner(box.Platform);
            var result = await runner.RunAsync(new()
            {
                FileName = PowerShell, Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded(script)],
                WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(15), Environment = box.Platform.ChildEnvironment()
            }).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(result.Succeeded, result.ErrorMessage + result.Stderr);
            var identity = result.Stdout.Trim().Split(':');
            Assert.Equal(2, identity.Length);
            Assert.True(int.TryParse(identity[0], out var childPid));
            Assert.True(long.TryParse(identity[1], out var startedTicks));
            try
            {
                childHandle = Process.GetProcessById(childPid);
                if (childHandle.StartTime.ToUniversalTime().Ticks != startedTicks)
                { childHandle.Dispose(); childHandle = null; }
            }
            catch (ArgumentException) { }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (Running(childPid)) await Task.Delay(20, deadline.Token);
            Assert.False(unrelated.HasExited);
            Assert.Empty(runner.OwnedProcessIds);
        }
        finally
        {
            if (childHandle is not null)
            {
                if (!childHandle.HasExited) childHandle.Kill(entireProcessTree: true);
                await childHandle.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                childHandle.Dispose();
            }
            if (!unrelated.HasExited) unrelated.Kill(entireProcessTree: true);
            await unrelated.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static bool Running(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
}
