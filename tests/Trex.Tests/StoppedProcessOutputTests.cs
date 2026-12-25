using System.Text;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 47: when T-Rex stops a program (deadline, silence or the user's stop), the output it printed up to its end is still read
/// before the result is decided, so a last line (for example a command the agent started) is not lost. Output that could not be read to its
/// end is reported as incomplete, which the engine treats as possible activity.
/// </summary>
public sealed class StoppedProcessOutputTests
{
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string Encoded(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>Prints a last line without a line break, then hangs until it is stopped.</summary>
    private static ProcessRequest PrintsThenHangs(string folder, Action<string> onLine) => OperatingSystem.IsWindows()
        ? new() { FileName = PowerShell, WorkingDirectory = folder, Timeout = TimeSpan.FromSeconds(4), OnStdoutLine = onLine,
            Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("[Console]::Out.Write('command-started-marker'); [Console]::Out.Flush(); Start-Sleep -Seconds 60")] }
        : new() { FileName = "/bin/sh", WorkingDirectory = folder, Timeout = TimeSpan.FromSeconds(4), OnStdoutLine = onLine,
            Arguments = ["-c", "printf command-started-marker; sleep 60"] };

    [Fact]
    public async Task A_stopped_program_last_output_is_read_and_reported()
    {
        using var box = new Sandbox("stopped-output");
        var lines = new List<string>();
        var request = PrintsThenHangs(box.Project, line => { lock (lines) lines.Add(line); });
        var result = await new ProcessRunner(box.Platform).RunAsync(request).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ProcessOutcome.TimedOut, result.Outcome);
        Assert.Contains("command-started-marker", result.Stdout);
        lock (lines) Assert.Contains("command-started-marker", lines);
        // Everything was read to the end, so nothing is reported as unread.
        Assert.False(result.StreamsIncomplete);
    }

    [Fact]
    public async Task A_background_child_holding_the_pipe_does_not_delay_the_answer()
    {
        // The program prints its answer and exits 0, but a child it started still holds stdout open. The answer is complete, and waiting
        // for an end that will not come makes every reply from an agent that starts a server arrive seconds late for no visible reason.
        using var box = new Sandbox("leftover-pipe");
        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest { FileName = PowerShell, WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(30),
                Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("Write-Output 'done'; Start-Process -NoNewWindow -FilePath 'powershell' -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 20'")] }
            : new ProcessRequest { FileName = "/bin/sh", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(30),
                Arguments = ["-c", "sleep 20 & printf 'done\\n'"] };
        var result = await new ProcessRunner(box.Platform).RunAsync(request).WaitAsync(TimeSpan.FromSeconds(40));

        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        Assert.Contains("done", result.Stdout);
        Assert.True(result.StreamsIncomplete);
        // A child that holds the pipe and says nothing costs one quiet window, not a fixed wait on every run that leaves one behind.
        // The child lives 20 seconds, so an answer that waited for the pipe to close cannot come back in less than 20: this budget only has
        // to separate that from the answer itself, which is one process start plus the quiet window and has been measured at 0.7 s and 2.0 s
        // on Windows CI. Eight seconds leaves a loaded runner's cold start its room and is still far inside the 20 a wait on the child costs.
        var budget = TimeSpan.FromSeconds(8);
        Assert.True(result.Duration < budget, $"The answer waited {result.Duration.TotalSeconds:0.00}s for a pipe a background child still holds (budget {budget.TotalSeconds:0}s, the child lives 20 s).");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_program_opened_for_the_person_stays_open_and_nothing_else_does(bool keep)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("opened-window");
        // A window of the test's own, off the screen, beside a program without one.
        var window = Encoded("Add-Type -AssemblyName System.Windows.Forms; $f = New-Object Windows.Forms.Form; $f.StartPosition = 'Manual'; $f.Left = -9000; $f.ShowInTaskbar = $false; "
            + "$f.Add_Shown({ Set-Content shown $PID }); $f.ShowDialog()");
        var script = $"Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile','-STA','-EncodedCommand','{window}'; "
            + "$q = Start-Process powershell -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 60'; Set-Content quiet $q.Id; "
            + "for ($i = 0; $i -lt 150 -and -not (Test-Path shown); $i++) { Start-Sleep -Milliseconds 100 }; Start-Sleep -Milliseconds 300";
        var result = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest { FileName = PowerShell, WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(40),
            KeepOpenedWindows = keep, Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded(script)] });
        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        System.Diagnostics.Process? Running(string file)
        {
            try { var found = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(box.Project, file)).Trim())); return found.HasExited ? null : found; }
            catch (ArgumentException) { return null; }
        }
        await Task.Delay(500);
        using var shown = Running("shown");
        try
        {
            Assert.Equal(keep, shown is not null);
            Assert.Null(Running("quiet"));
        }
        finally { shown?.Kill(); shown?.WaitForExit(5000); }
    }

    [Fact]
    public async Task A_child_still_writing_after_the_exit_is_read_until_it_stops()
    {
        // The drain follows the output, so a child that keeps writing is not cut off at the first quiet moment.
        using var box = new Sandbox("leftover-flush");
        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest { FileName = PowerShell, WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(30),
                Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("Start-Process -NoNewWindow -FilePath 'powershell' -ArgumentList '-NoProfile','-Command','Start-Sleep -Milliseconds 100; Write-Output later' | Out-Null; Write-Output 'done'")] }
            : new ProcessRequest { FileName = "/bin/sh", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(30),
                Arguments = ["-c", "(sleep 0.1; printf 'later\\n') & printf 'done\\n'"] };
        var result = await new ProcessRunner(box.Platform).RunAsync(request).WaitAsync(TimeSpan.FromSeconds(40));

        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        Assert.Contains("done", result.Stdout);
        Assert.Contains("later", result.Stdout);
    }

    [Fact]
    public void A_process_handle_that_cannot_be_asked_is_not_reported_as_exited()
    {
        // "Do not know" must never read as "exited": that answer skips the kill, and a stuck child then runs where nobody can see it.
        using var neverStarted = new System.Diagnostics.Process();
        var handle = new ProcessHandle(neverStarted);
        Assert.False(handle.HasExited);
    }

    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"build","title":"Build A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";

    [Fact]
    public async Task A_command_line_still_in_the_pipe_when_the_run_stops_counts_as_activity_and_is_not_replaced()
    {
        using var box = new Sandbox("stopped-command");
        var calls = 0;
        var first = new FixtureAdapter("first", box.Platform, async (adapter, invocation, token) =>
        {
            if (++calls == 1) return new() { Outcome = RunOutcome.Ok, Text = Plan };
            // The agent's last line (a command it started) is still in the pipe when the run is stopped.
            var run = await adapter.RunChildAsync(PrintsThenHangs(invocation.WorkingDirectory, line =>
            {
                if (line.Contains("command-started-marker", StringComparison.Ordinal))
                    invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "npm install")
                        { EventKind = RuntimeEventKind.CommandStarted, Id = "command-1", Surface = AgentSurface.Terminal, Command = "npm install" });
            }), token);
            // A provider error reported at the stop: the kind of failure that otherwise moves the task to another agent.
            return new() { Outcome = RunOutcome.Failed, Reason = "Provider error", FallbackEligible = true, ProcessOutcome = run.Outcome, StreamsIncomplete = run.StreamsIncomplete };
        });
        var next = new FixtureAdapter("next", box.Platform, (_, _, _) => Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "must not take over" }));
        var leader = new TeamMember(first, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader, new TeamMember(next, null, null, true, PrivacyKind.Local)], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [first, next]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        var task = Assert.Single(session.Tasks, item => item.Title == "Build A");
        Assert.Contains(session.Runs, run => run.TaskId == task.Id && run.SideEffectsPossible);
        Assert.DoesNotContain(next.Calls, call => call.Prompt.Contains("Write a.txt", StringComparison.Ordinal));
        Assert.Contains(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<FixtureAdapter, AgentInvocation, CancellationToken, Task<AgentRunResult>> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Calls { get; } = [];
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
            { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.CodeReview };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public Task<ProcessResult> RunChildAsync(ProcessRequest request, CancellationToken token) => Runner.RunAsync(request, token);
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Calls.Add(invocation); return reply(this, invocation, cancellationToken); }
    }
}
