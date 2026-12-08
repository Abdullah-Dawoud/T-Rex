using System.Diagnostics;
using System.Text;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The window shows "Continue unfinished work" for a saved session it can continue; the terminal has to say the same thing, with the command
/// to type, and has to stay silent when the rule says no. Both halves are asserted against the real command-line app.
/// </summary>
public sealed class CliContinueHintTests
{
    private static string CliPath
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
            if (directory is null) throw new InvalidOperationException("Repository root not found.");
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
            return Path.Combine(directory.FullName, "src", "Trex.Cli", "bin", configuration, "net10.0", OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        }
    }

    private static (int ExitCode, string Output) Run(Sandbox box, params string[] arguments)
    {
        var start = new ProcessStartInfo(CliPath)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = box.Project,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["TREX_HOME"] = box.Home;
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromSeconds(90))) { process.Kill(entireProcessTree: true); throw new TimeoutException("The command-line app did not finish.\n" + output); }
        process.WaitForExit();
        lock (output) return (process.ExitCode, output.ToString());
    }

    private static Session Saved(Sandbox box, SessionStatus status, bool neverStarted)
    {
        var session = new Session { Request = "Do the thing.", Status = status, Mode = "build", Project = box.Project };
        session.Tasks.Add(new TaskItem { Id = "b", Title = "Second", State = TaskState.Cancelled, QueuedAtInterruption = neverStarted });
        new SessionStore(box.Platform.Paths.Sessions).Save(session);
        return session;
    }

    [Fact]
    public void A_saved_session_that_can_be_continued_prints_the_command()
    {
        using var box = new Sandbox("cli-continue-hint");
        var session = Saved(box, SessionStatus.Interrupted, neverStarted: true);
        Assert.True(RequestEngine.CanContinue(session));

        var shown = Run(box, "sessions", "show", session.Id);

        Assert.Contains("Continue unfinished work", shown.Output);
        Assert.Contains($"trex sessions continue {session.Id}", shown.Output);
    }

    [Fact]
    public void A_session_the_rule_refuses_prints_no_continue_and_the_command_starts_nothing()
    {
        using var box = new Sandbox("cli-continue-refused");
        var session = Saved(box, SessionStatus.Cancelled, neverStarted: false);
        Assert.False(RequestEngine.CanContinue(session));

        var shown = Run(box, "sessions", "show", session.Id);
        Assert.DoesNotContain("Continue unfinished work", shown.Output);

        var continued = Run(box, "sessions", "continue", session.Id);
        Assert.Equal(2, continued.ExitCode);
        Assert.Contains("nothing safe to continue", continued.Output);
    }
}
