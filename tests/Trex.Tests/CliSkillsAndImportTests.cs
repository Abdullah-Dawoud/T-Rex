using System.Diagnostics;
using System.Text;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// The terminal cannot show the review the app shows before a skill is enabled, and it must not apply an imported settings file by itself.
/// Both commands are run as real processes with standard input closed, which is the non-interactive case.
/// </summary>
public sealed class CliSkillsAndImportTests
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

    private static string InstalledFile(Sandbox box) => Path.Combine(box.Platform.Paths.Skills, "installed.json");

    [Fact]
    public void Skills_install_from_the_terminal_refuses_and_points_to_the_app()
    {
        using var box = new Sandbox("cli-skills-install");
        var before = File.Exists(InstalledFile(box)) ? File.ReadAllText(InstalledFile(box)) : "";

        var run = Run(box, "skills", "install", "context7");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("happens in the T-Rex app", run.Output);
        Assert.Contains("nothing was installed or updated", run.Output);
        Assert.Equal(before, File.Exists(InstalledFile(box)) ? File.ReadAllText(InstalledFile(box)) : "");
    }

    [Fact]
    public void Skills_update_from_the_terminal_refuses_and_points_to_the_app()
    {
        using var box = new Sandbox("cli-skills-update");
        var before = File.Exists(InstalledFile(box)) ? File.ReadAllText(InstalledFile(box)) : "";

        var run = Run(box, "skills", "update");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("happens in the T-Rex app", run.Output);
        Assert.Equal(before, File.Exists(InstalledFile(box)) ? File.ReadAllText(InstalledFile(box)) : "");
    }

    [Fact]
    public void Skills_list_and_catalog_still_work_from_the_terminal()
    {
        using var box = new Sandbox("cli-skills-list");
        Assert.Equal(0, Run(box, "skills", "list").ExitCode);
        Assert.Equal(0, Run(box, "skills", "catalog").ExitCode);
    }

    [Fact]
    public void Settings_import_without_a_terminal_names_the_changes_and_applies_nothing()
    {
        using var box = new Sandbox("cli-settings-import-refused");
        var core = box.Core();
        core.Settings.Theme = ThemeChoice.Dark;
        core.SaveSettings(core.Settings);
        var file = Path.Combine(box.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: true, []);
        core.Settings.Theme = ThemeChoice.Light;
        core.SaveSettings(core.Settings);

        var run = Run(box, "settings", "import", file);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("This import changes:", run.Output);
        Assert.Contains("theme", run.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--yes does not answer this one", run.Output);
        Assert.Equal(ThemeChoice.Light, core.SettingsStore.Load().Theme);
    }

    [Fact]
    public void Settings_import_applies_the_preview_when_it_is_confirmed()
    {
        using var box = new Sandbox("cli-settings-import-confirmed");
        var core = box.Core();
        core.Settings.Theme = ThemeChoice.Dark;
        core.SaveSettings(core.Settings);
        var file = Path.Combine(box.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: true, []);
        core.Settings.Theme = ThemeChoice.Light;
        core.SaveSettings(core.Settings);

        var run = Run(box, "settings", "import", file, "--confirm");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("This import changes:", run.Output);
        Assert.Equal(ThemeChoice.Dark, core.SettingsStore.Load().Theme);
    }
}
