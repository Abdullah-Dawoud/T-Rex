using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trex.Tests;

/// <summary>
/// Linux: install/trex-install.sh against small fixture packages whose programs are shell scripts. HOME and the XDG folders point into a
/// temporary folder.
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

    /// <summary>A signed-off package of one version, as the release build lays it out for Linux, and its checksum.</summary>
    private (string Package, string Hash) Package(string version)
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "stage-" + version, "trex")).FullName;
        Executable(Path.Combine(app, "trex"), "#!/bin/sh\n[ \"$1\" = version ] && echo \"T-Rex $(cat \"$(dirname \"$0\")/VERSION\") (fixture)\"\n");
        Executable(Path.Combine(app, "T-Rex"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(app, "VERSION"), version + "\n");
        var package = Path.Combine(_root, $"trex-{version}-linux-x64.tar.gz");
        Assert.Equal(0, Run("/bin/tar", "-czf", package, "-C", Path.GetDirectoryName(app)!, "trex").Code);
        return (package, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant());
    }

    [LinuxFact]
    public void An_install_is_updated_in_place_and_an_uninstall_removes_the_program_its_commands_and_its_start_entry()
    {
        var script = Path.Combine(RepositoryRoot(), "install", "trex-install.sh");
        var installed = Path.Combine(_root, "home", ".local", "share", "trex", "app");
        var result = Path.Combine(_root, "data", "cache", "updates", "update-result.json");
        foreach (var version in new[] { "2.0.0", "2.1.0" })
        {
            var (package, hash) = Package(version);
            var (code, output) = Run("/bin/sh", script, "--package", package, "--sha256", hash, "--no-launch", "--result-file", result);
            Assert.True(code == 0, output);
            Assert.True(JsonNode.Parse(File.ReadAllText(result))!["ok"]!.GetValue<bool>());
            Assert.Equal(version, File.ReadAllText(Path.Combine(installed, "VERSION")).Trim());
        }
        Assert.Equal(["app"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed)!).Select(Path.GetFileName));

        // An entry that starts this installation, whatever wrote it, and one that starts something else.
        var autostart = Directory.CreateDirectory(Path.Combine(_root, "home", ".config", "autostart")).FullName;
        File.WriteAllText(Path.Combine(autostart, "earlier-name.desktop"), $"[Desktop Entry]\nExec=\"{installed}/T-Rex\" --minimized\n");
        File.WriteAllText(Path.Combine(autostart, "other.desktop"), "[Desktop Entry]\nExec=\"/opt/other/app\"\n");
        var (removed, removeOutput) = Run("/bin/sh", script, "--uninstall");
        Assert.True(removed == 0, removeOutput);
        Assert.False(Directory.Exists(installed));
        Assert.False(File.Exists(Path.Combine(_root, "home", ".local", "bin", "trex")));
        Assert.False(File.Exists(Path.Combine(_root, "home", ".local", "share", "applications", "trex.desktop")));
        Assert.Equal(["other.desktop"], Directory.EnumerateFiles(autostart).Select(Path.GetFileName));
    }

    [LinuxFact]
    public void A_custom_location_gets_trex_and_T_Rex_commands_a_stale_link_is_replaced_and_the_profile_finds_them()
    {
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
