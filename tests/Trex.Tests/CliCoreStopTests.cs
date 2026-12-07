using System.Diagnostics;
using Trex.Core.Settings;

namespace Trex.Tests;

// Work order item 118: CleanExit was written on every start and stop and read by nothing, and the CLI never stopped its core.
public sealed class CliCoreStopTests
{
    [Fact]
    public void The_unused_clean_exit_flag_is_gone()
    {
        Assert.Null(typeof(AppState).GetProperty("CleanExit"));
    }

    [Fact]
    public async Task A_cli_command_stops_the_core_it_started()
    {
        using var box = new Sandbox("cli-stop");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var configuration = AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug";
        var exe = OperatingSystem.IsWindows() ? "trex.exe" : "trex";
        var path = Path.Combine(root!.FullName, "src", "Trex.Cli", "bin", configuration, "net10.0", exe);
        var sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Trex.Cli", configuration, "net10.0", exe));
        if (File.Exists(sibling)) path = sibling;
        var psi = new ProcessStartInfo(path, ["sessions", "list"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["TREX_HOME"] = box.Home;
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        await Task.WhenAll(output, errors);

        Assert.True(process.ExitCode == 0, await errors);
        var log = string.Join("\n", Directory.EnumerateFiles(box.Home, "*", SearchOption.AllDirectories)
            .Where(file => file.Contains("log", StringComparison.OrdinalIgnoreCase)).Select(file => File.ReadAllText(file)));
        Assert.Contains("app_start", log);
        Assert.Contains("app_stop", log);
    }
}
