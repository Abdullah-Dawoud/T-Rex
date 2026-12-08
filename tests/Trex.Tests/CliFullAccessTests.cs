using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Runs the built command-line app as a real process with fake agents. Standard input is closed, so there is never a terminal to answer a
/// question: these tests cover the refusals, the second opt-in and what an accepted Full Access run prints and records.
/// </summary>
public sealed class CliFullAccessTests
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

    private const string WritePlan = """{"goal_status":"CONTINUE","reason":"Write report.","tasks":[{"id":"report","title":"Write report","objective":"Create report.md","executor":"Codex","dependencies":[],"affected_files":["report.md"]}]}""";
    private const string DonePlan = """{"goal_status":"COMPLETE","reason":"Report ready.","verification":"report.md exists.","tasks":[]}""";

    private static string[] LedgerLines(Sandbox box)
    {
        var path = Path.Combine(box.Platform.Paths.DataRoot, "access-grants.jsonl");
        return File.Exists(path) ? File.ReadAllLines(path) : [];
    }

    private static string ProjectFile(Sandbox box)
    {
        var folder = box.Platform.Paths.Projects;
        return Directory.Exists(folder) ? Assert.Single(Directory.GetFiles(folder, "*.json")) : "";
    }

    [Fact]
    public void Help_lists_both_flags_and_says_yes_does_not_grant_full_access()
    {
        using var box = new Sandbox("cli-full-access-help");
        var help = Run(box, "help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("--full-access", help.Output);
        Assert.Contains("--accept-full-access", help.Output);
        var yesLine = help.Output.Split('\n').First(line => line.Contains("--yes") && line.Contains("grant"));
        Assert.Contains("does not grant Full Access", yesLine);
    }

    [Fact]
    public void Yes_alone_keeps_the_users_permissions_and_prints_no_full_access_grant()
    {
        using var box = new Sandbox("cli-yes-only");
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--mode", "build", "--yes");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("--yes given: allowed.", run.Output);
        Assert.DoesNotContain(FullAccessPolicy.GrantBanner, run.Output);
        Assert.DoesNotContain(FullAccessPolicy.GrantConfirmation, run.Output);
        Assert.Empty(LedgerLines(box));
    }

    [Fact]
    public void A_flag_value_that_looks_like_yes_does_not_answer_prompts()
    {
        using var box = new Sandbox("cli-yes-as-value");
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        // -y is the value of --team here, not a flag of its own: it must not turn on the blanket allowance.
        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--team", "-y", "--mode", "build");
        Assert.Contains("No terminal to ask; not allowed. Use --yes to allow.", run.Output);
        Assert.DoesNotContain("--yes given: allowed.", run.Output);
        Assert.False(File.Exists(Path.Combine(box.Project, "report.md")));
    }

    [Fact]
    public void Full_access_without_a_terminal_refuses_and_names_the_second_opt_in()
    {
        using var box = new Sandbox("cli-full-access-refused");
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--mode", "build", "--full-access");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("--accept-full-access", run.Output);
        Assert.Contains("Nothing was started.", run.Output);
        Assert.DoesNotContain("RESULT:", run.Output);
        Assert.False(File.Exists(Path.Combine(box.Project, "report.md")));
        Assert.Empty(LedgerLines(box));
        Assert.DoesNotContain(box.FakeLog(), line => line.Contains("worker", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Full_access_with_the_second_opt_in_prints_the_grant_the_banner_and_records_it()
    {
        using var box = new Sandbox("cli-full-access-accepted");
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--mode", "build", "--full-access", "--accept-full-access");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains(FullAccessPolicy.GrantConfirmation, run.Output);
        Assert.Contains(FullAccessPolicy.GrantBanner, run.Output);
        Assert.Contains("RESULT:", run.Output);
        Assert.True(File.Exists(Path.Combine(box.Project, "report.md")), run.Output);

        var ledger = LedgerLines(box);
        Assert.Contains(ledger, line => line.Contains("\"codex\"", StringComparison.Ordinal) && line.Contains("danger-full-access", StringComparison.Ordinal));
        Assert.Contains(ledger, line => line.Contains("run only", StringComparison.Ordinal));
    }

    [Fact]
    public void An_accepted_full_access_run_leaves_the_project_file_unchanged()
    {
        using var box = new Sandbox("cli-full-access-no-write");
        var core = box.Core();
        try { core.SettingsStore.SaveProject(core.SettingsStore.LoadProject(box.Project)); }
        finally { core.Stop(); }
        var file = ProjectFile(box);
        Assert.NotEqual("", file);
        var before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--mode", "build", "--full-access", "--accept-full-access");
        Assert.Equal(0, run.ExitCode);
        var after = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Equal(before, after);
    }

    [Fact]
    public void Approvals_set_to_ask_every_time_refuse_full_access()
    {
        using var box = new Sandbox("cli-full-access-ask-every-time");
        var core = box.Core();
        try
        {
            core.Settings.Approvals.Mode = ApprovalMode.AskEveryTime;
            core.SaveSettings(core.Settings);
        }
        finally { core.Stop(); }
        box.Mode("codex", "ok");
        box.LeaderPlans(WritePlan, DonePlan);

        var run = Run(box, "run", "Create report.md with a short summary", "--project", box.Project, "--agents", "codex", "--mode", "build", "--full-access", "--accept-full-access");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("ask every time", run.Output);
        Assert.Contains("Nothing was started.", run.Output);
        Assert.DoesNotContain(FullAccessPolicy.GrantBanner, run.Output);
        Assert.False(File.Exists(Path.Combine(box.Project, "report.md")));
    }

    [Fact]
    public void Attach_without_a_path_is_refused_instead_of_crashing()
    {
        using var box = new Sandbox("cli-attach-missing");
        var run = Run(box, "run", "Create report.md", "--attach");
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("--attach needs a file path.", run.Output);
    }
}
