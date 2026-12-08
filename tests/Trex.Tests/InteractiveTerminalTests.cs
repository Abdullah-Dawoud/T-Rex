using System.Text;
using Trex.Core.Runtime;

namespace Trex.Tests;

public sealed class InteractiveTerminalTests
{
    [Fact]
    public async Task Multiline_commands_keep_functions_and_report_real_directory_after_errors()
    {
        using var sandbox = new Sandbox("terminal-multiline");
        var folder = Path.Combine(sandbox.Project, "مراجعة café");
        Directory.CreateDirectory(folder);
        await using var session = new InteractiveTerminalSession(sandbox.Platform, sandbox.Project);
        var text = new StringBuilder();
        session.Output += (_, chunk) => { lock (text) text.Append(chunk); };
        session.Start();
        Assert.NotEmpty(session.ShellName);
        await session.SendCommandAsync(OperatingSystem.IsWindows()
            ? "function Get-TerminalValue {\n 'multiline-value'\n}\nSet-Location -LiteralPath '" + folder.Replace("'", "''") + "'\nthrow 'test-command-failure'"
            : "terminal_value() {\n printf multiline-value\n}\ncd '" + folder.Replace("'", "'\\''") + "'\nfalse");
        await WaitForAsync(() => !session.IsCommandRunning && session.CurrentDirectory == folder);
        await session.SendCommandAsync(OperatingSystem.IsWindows() ? "Get-TerminalValue" : "terminal_value");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("multiline-value"); });
        await WaitForAsync(() => !session.IsCommandRunning);
        lock (text) Assert.DoesNotContain("TREX_", text.ToString());
    }

    [Fact]
    public async Task Shell_preserves_variables_directory_and_accepts_prompt_input()
    {
        using var sandbox = new Sandbox("terminal");
        await using var session = new InteractiveTerminalSession(sandbox.Platform, sandbox.Project);
        var text = new StringBuilder();
        session.Output += (_, chunk) => { lock (text) text.Append(chunk); };
        session.Start();
        var windows = OperatingSystem.IsWindows();
        await session.SendCommandAsync(windows ? "$terminalValue = 'persistent-value'; Set-Location .." : "terminalValue=persistent-value; cd ..");
        await session.SendCommandAsync(windows ? "Write-Output $terminalValue; Write-Output (Get-Location).Path" : "printf '%s\\n' \"$terminalValue\"; pwd");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("persistent-value") && text.ToString().Contains(sandbox.Root); }, () => { lock (text) return text.ToString() + " | expected folder " + sandbox.Root; });
        await WaitForAsync(() => !session.IsCommandRunning && session.CurrentDirectory == sandbox.Root);
        await session.SendCommandAsync(windows ? "Write-Output 'café 你好'" : "printf 'café 你好\\n'");
        try { await WaitForAsync(() => { lock (text) return text.ToString().Contains("café 你好"); }); }
        catch (OperationCanceledException) { lock (text) Assert.Fail("Unicode output missing: " + text); }
        await WaitForAsync(() => !session.IsCommandRunning);
        await session.SendCommandAsync(windows ? "[Console]::Write('input-ready'); $answer = [Console]::ReadLine(); Write-Output ('answer=' + $answer)" : "printf input-ready; read answer; printf 'answer=%s\\n' \"$answer\"");
        // Let the shell enter the command before sending raw input: PowerShell's
        // command reader can otherwise read ahead and consume it as shell code.
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("input-ready"); }, () => { lock (text) return text.ToString(); });
        await session.SendLineAsync("hello-input");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("answer=hello-input"); }, () => { lock (text) return text.ToString(); });
        Assert.True(session.IsRunning);
        await session.StopAsync();
        Assert.False(session.IsRunning);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SendCommandAsync("echo must-not-run"));
    }

    [Fact]
    public async Task Output_streams_without_newline_and_stop_requires_explicit_restart()
    {
        using var sandbox = new Sandbox("terminal-stream");
        var log = new TrexLog(Path.Combine(sandbox.Root, "terminal-audit"));
        await using var session = new InteractiveTerminalSession(sandbox.Platform, sandbox.Project, log);
        var text = new StringBuilder();
        session.Output += (_, chunk) => { lock (text) text.Append(chunk); };
        session.Start();
        await session.SendCommandAsync(OperatingSystem.IsWindows()
            ? "[Console]::Write('partial-output'); [Console]::Error.Write('stderr-output'); Start-Sleep -Seconds 30"
            : "printf partial-output; printf stderr-output >&2; sleep 30");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("partial-output") && text.ToString().Contains("stderr-output"); });
        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(session.IsRunning);
        session.Start();
        Assert.True(session.IsRunning);
        await session.SendCommandAsync("exit");
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(session.IsRunning);
        var audit = File.ReadAllText(log.CurrentFile);
        Assert.Contains("user_terminal_started", audit);
        Assert.Contains("\"origin\":\"user\"", audit);
        Assert.Contains("shell_command", audit);
        Assert.DoesNotContain("partial-output", audit);
        Assert.DoesNotContain("Start-Sleep", audit);
    }

    [Fact]
    public async Task Native_program_prompt_receives_raw_input()
    {
        using var sandbox = new Sandbox("terminal-native-input");
        await using var session = new InteractiveTerminalSession(sandbox.Platform, sandbox.Project);
        var text = new StringBuilder();
        session.Output += (_, chunk) => { lock (text) text.Append(chunk); };
        session.Start();
        if (OperatingSystem.IsWindows())
        {
            var shell = sandbox.Platform.FindExecutable("pwsh") ?? sandbox.Platform.FindExecutable("powershell")!;
            var script = "[Console]::Write('native-ready'); $answer = [Console]::ReadLine(); [Console]::WriteLine('native-answer=' + $answer)";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            await session.SendCommandAsync("& '" + shell.Replace("'", "''") + "' -NoProfile -EncodedCommand " + encoded);
        }
        else await session.SendCommandAsync("sh -c 'printf native-ready; read answer; printf native-answer=$answer'");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("native-ready"); }, () => { lock (text) return text.ToString(); });
        Assert.True(session.IsCommandRunning);
        await session.SendLineAsync("program-input");
        await WaitForAsync(() => { lock (text) return text.ToString().Contains("native-answer=program-input"); }, () => { lock (text) return text.ToString(); });
        await WaitForAsync(() => !session.IsCommandRunning);
        lock (text) Assert.DoesNotContain("TREX_", text.ToString());
    }

    [Fact]
    public async Task Interrupt_kills_child_process_and_disposal_prevents_restart()
    {
        using var sandbox = new Sandbox("terminal-tree");
        await using var session = new InteractiveTerminalSession(sandbox.Platform, sandbox.Project);
        var pidFile = Path.Combine(sandbox.Project, "child.pid");
        // The pid this run writes, never one a previous run left behind in a reused project folder.
        File.Delete(pidFile);
        session.Start();
        if (OperatingSystem.IsWindows())
        {
            var shell = sandbox.Platform.FindExecutable("pwsh") ?? sandbox.Platform.FindExecutable("powershell")!;
            await session.SendCommandAsync("$child = Start-Process -FilePath '" + shell.Replace("'", "''") +
                "' -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 30' -WindowStyle Hidden -PassThru; " +
                "[IO.File]::WriteAllText('child.pid', [string]$child.Id); Start-Sleep -Seconds 30");
        }
        else await session.SendCommandAsync("sleep 30 & echo $! > child.pid; wait");
        await WaitForAsync(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0);
        var childId = int.Parse(File.ReadAllText(pidFile).Trim());
        using var child = System.Diagnostics.Process.GetProcessById(childId);
        await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        if (OperatingSystem.IsWindows()) await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        else
        {
            // The shell started this child, not the test. On Linux a foreign pid never reports HasExited, even once it is gone, so
            // ask the operating system: the child must not outlive the terminal that was stopped.
            for (var i = 0; i < 100 && File.Exists("/proc/" + childId); i++) await Task.Delay(50);
            Assert.False(File.Exists("/proc/" + childId), "The command's child process outlived the stopped terminal.");
        }
        Assert.True(OperatingSystem.IsWindows() ? child.HasExited : !File.Exists("/proc/" + childId));
        await session.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(session.Start);
    }

    private static async Task WaitForAsync(Func<bool> condition, Func<string>? screen = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { while (!condition()) await Task.Delay(30, timeout.Token); }
        catch (OperationCanceledException) when (screen is not null) { Assert.Fail("Timed out. Terminal output: " + screen()); }
    }
}
