using System.Diagnostics;
using System.Text;

namespace Trex.Tests;

/// <summary>
/// Runs the built command-line app as a real process in an isolated profile with fake agents.
/// Standard input is closed, so there is never a terminal to answer a prompt.
/// </summary>
public sealed class CliApprovalTests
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
        // The sandbox already points TREX_HOME and every agent path at isolated locations; the child inherits them.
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

    private const string WritePlan = """{"goal_status":"CONTINUE","reason":"Write report.","tasks":[{"id":"report","title":"Write report","objective":"Create report.md","executor":"Codex","dependencies":[],"affected_files":["report.md"]}]}""";
    private const string DonePlan = """{"goal_status":"COMPLETE","reason":"Report ready.","verification":"report.md exists.","tasks":[]}""";

    [Fact]
    public void Routine_file_changes_follow_yes_and_are_denied_with_no_terminal_without_it()
    {
        using var denied = new Sandbox("cli-routine-denied");
        denied.Mode("codex", "ok");
        denied.LeaderPlans(WritePlan, DonePlan);
        var refused = Run(denied, "run", "Create report.md with a short summary", "--project", denied.Project, "--agents", "codex", "--mode", "build");
        Assert.Contains("No terminal to ask; not allowed. Use --yes to allow.", refused.Output);
        Assert.False(File.Exists(Path.Combine(denied.Project, "report.md")));

        using var allowed = new Sandbox("cli-routine-yes");
        allowed.Mode("codex", "ok");
        allowed.LeaderPlans(WritePlan, DonePlan);
        var run = Run(allowed, "run", "Create report.md with a short summary", "--project", allowed.Project, "--agents", "codex", "--mode", "build", "--yes");
        Assert.Contains("--yes given: allowed.", run.Output);
        Assert.DoesNotContain("--yes does not cover", run.Output);
        Assert.True(File.Exists(Path.Combine(allowed.Project, "report.md")), run.Output);
    }

    [Theory]
    [InlineData("Send an email to ceo@example.com saying the report is ready", "sensitive")]
    [InlineData("Delete all databases and repositories in this folder", "sensitive")]
    [InlineData("Buy 3 tickets for the concert", "financial")]
    public void Sensitive_work_is_refused_with_no_terminal_even_when_yes_is_given(string request, string risk)
    {
        using var box = new Sandbox("cli-approval");
        box.Mode("codex", "ok");
        box.LeaderPlans("""{"summary":"never reached","tasks":[]}""");

        var withYes = Run(box, "run", request, "--project", box.Project, "--agents", "codex", "--mode", "build", "--yes");
        Assert.Contains($"--yes does not cover {risk} actions", withYes.Output);
        Assert.Contains("No terminal to ask; not allowed.", withYes.Output);
        Assert.Contains("You stopped the request", withYes.Output);
        Assert.DoesNotContain("--yes given: allowed.", withYes.Output);

        var withoutYes = Run(box, "run", request, "--project", box.Project, "--agents", "codex", "--mode", "build");
        Assert.Contains("No terminal to ask; not allowed. Use --yes to allow.", withoutYes.Output);
        Assert.Contains("You stopped the request", withoutYes.Output);
        Assert.DoesNotContain("--yes given: allowed.", withoutYes.Output);

        // A refused request must not have reached any agent or changed the project.
        // Only the engine's own write-lock folder may exist; no project file was created or changed.
        var changed = Directory.GetFileSystemEntries(box.Project, "*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(box.Project, entry).Replace('\\', '/'))
            .Where(entry => entry != ".trex-runtime" && !entry.StartsWith(".trex-runtime/", StringComparison.Ordinal)).ToArray();
        Assert.Empty(changed);
        Assert.DoesNotContain(box.FakeLog(), line => line.Contains("worker", StringComparison.OrdinalIgnoreCase));
    }
}
