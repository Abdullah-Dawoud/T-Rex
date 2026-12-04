using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trex.Tests;

/// <summary>
/// Linux: the AGEX installer from commit 58775f2 (which AGEX installs run for "Install now") against the compatibility package
/// layout, then install/trex-install.sh moving that installation to the T-Rex folder. Fixture programs are small shell scripts;
/// HOME and XDG_DATA_HOME point into a temporary folder.
/// </summary>
public sealed class InstallerScriptUnixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trex-tests", "installer-unix-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private (int Code, string Output) Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["HOME"] = Path.Combine(_root, "home");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(_root, "home", ".local", "share");
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(_root, "home", ".config");
        start.Environment["TREX_HOME"] = Path.Combine(_root, "data");
        start.Environment["DISPLAY"] = null;
        start.Environment["WAYLAND_DISPLAY"] = null;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("The installer did not finish."); }
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static void Executable(string path, string content)
    {
        File.WriteAllText(path, content.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void The_AGEX_installer_accepts_the_compatibility_layout_and_T_Rex_then_moves_the_install_and_keeps_an_agex_command()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/curl") && !File.Exists("/bin/curl")) return;
        // The layout tools/New-CompatPackage.ps1 produces for linux-*: a top folder "agex" with the app and its two forwarders.
        var app = Directory.CreateDirectory(Path.Combine(_root, "stage", "agex")).FullName;
        const string cli = "#!/bin/sh\n[ \"$1\" = version ] && echo \"T-Rex $(cat \"$(dirname \"$0\")/VERSION\") (fixture)\"\n";
        foreach (var name in new[] { "trex", "agex" }) Executable(Path.Combine(app, name), cli);
        foreach (var name in new[] { "T-Rex", "AgexDesktop" }) Executable(Path.Combine(app, name), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(app, "VERSION"), "2.0.0\n");
        Directory.CreateDirectory(Path.Combine(app, "install"));
        File.Copy(Path.Combine(RepositoryRoot(), "install", "trex-install.sh"), Path.Combine(app, "install", "trex-install.sh"));
        var package = Path.Combine(_root, "agex-2.0.0-linux-x64.tar.gz");
        Assert.Equal(0, Run("/bin/tar", "-czf", package, "-C", Path.Combine(_root, "stage"), "agex").Code);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant();

        var (code, output) = Run("/bin/sh", Path.Combine(AppContext.BaseDirectory, "Fixtures", "agex-install-58775f2.sh"), "--package", package, "--sha256", hash, "--no-launch");
        Assert.True(code == 0, output);
        var legacy = Path.Combine(_root, "home", ".local", "share", "agex", "app");
        Assert.True(File.Exists(Path.Combine(legacy, "AgexDesktop")), output);

        var result = Path.Combine(_root, "data", "cache", "updates", "update-result.json");
        var (moved, moveOutput) = Run("/bin/sh", Path.Combine(legacy, "install", "trex-install.sh"), "--from-folder", legacy, "--no-launch", "--result-file", result);
        Assert.True(moved == 0, moveOutput);
        Assert.True(JsonNode.Parse(File.ReadAllText(result))!["ok"]!.GetValue<bool>());
        var installed = Path.Combine(_root, "home", ".local", "share", "trex", "app");
        Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(installed, "VERSION")).Trim());
        Assert.False(Directory.Exists(legacy));
        var agex = Path.Combine(_root, "home", ".local", "bin", "agex");
        Assert.Contains("agex is now trex", File.ReadAllText(agex));
        var (forwarded, forwardedOutput) = Run(agex, "version");
        Assert.Equal(0, forwarded);
        Assert.Contains("T-Rex 2.0.0", forwardedOutput);
    }

    [Fact]
    public void A_custom_location_gets_trex_and_T_Rex_commands_a_stale_link_is_replaced_and_the_profile_finds_them()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = Directory.CreateDirectory(Path.Combine(_root, "stage", "trex")).FullName;
        Executable(Path.Combine(app, "trex"), "#!/bin/sh\n[ \"$1\" = version ] && echo \"T-Rex $(cat \"$(dirname \"$0\")/VERSION\") (fixture)\"\n");
        Executable(Path.Combine(app, "T-Rex"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(app, "VERSION"), "2.0.0\n");
        var package = Path.Combine(_root, "trex-2.0.0-linux-x64.tar.gz");
        Assert.Equal(0, Run("/bin/tar", "-czf", package, "-C", Path.Combine(_root, "stage"), "trex").Code);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant();
        // A link left by an older install that no longer exists.
        var bin = Directory.CreateDirectory(Path.Combine(_root, "home", ".local", "bin")).FullName;
        File.CreateSymbolicLink(Path.Combine(bin, "trex"), Path.Combine(_root, "gone", "trex"));
        var custom = Path.Combine(_root, "custom", "T-Rex");

        var script = Path.Combine(RepositoryRoot(), "install", "trex-install.sh");
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { script, "--package", package, "--sha256", hash, "--no-launch", "--install-dir", custom }) start.ArgumentList.Add(argument);
        start.Environment["HOME"] = Path.Combine(_root, "home");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(_root, "home", ".local", "share");
        start.Environment["TREX_HOME"] = Path.Combine(_root, "data");
        start.Environment["SHELL"] = "/bin/bash";
        start.Environment["PATH"] = "/usr/bin:/bin";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);

        Assert.Equal(Path.Combine(custom, "trex"), new FileInfo(Path.Combine(bin, "trex")).LinkTarget);
        Assert.Equal(Path.Combine(custom, "T-Rex"), new FileInfo(Path.Combine(bin, "T-Rex")).LinkTarget);
        var profile = File.ReadAllText(Path.Combine(_root, "home", ".bashrc"));
        Assert.Contains("export PATH=\"" + bin + ":$PATH\"", profile);
        // Running again adds no second profile line, and a file the user owns is never replaced.
        File.Delete(Path.Combine(bin, "T-Rex"));
        File.WriteAllText(Path.Combine(bin, "T-Rex"), "user's own file");
        using var again = Process.Start(start)!;
        var againOutput = again.StandardOutput.ReadToEnd() + again.StandardError.ReadToEnd();
        again.WaitForExit();
        Assert.True(again.ExitCode == 0, againOutput);
        Assert.Single(File.ReadAllLines(Path.Combine(_root, "home", ".bashrc")), line => line.Contains(bin, StringComparison.Ordinal));
        Assert.Equal("user's own file", File.ReadAllText(Path.Combine(bin, "T-Rex")));
    }
}
