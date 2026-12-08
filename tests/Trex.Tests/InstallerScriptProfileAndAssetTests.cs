using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trex.Tests;

/// <summary>
/// Linux: what install/trex-install.sh does when the environment is not the happy path. A profile that mentions the folder without putting it on
/// PATH, a shell that does not read ~/.profile, a release that carries only the friendly asset name, and a failure message that carries a tab.
/// Fixture programs are small shell scripts and HOME points into a temporary folder; nothing is downloaded from the network.
/// </summary>
public sealed class InstallerScriptProfileAndAssetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trex-tests", "installer-profile-" + Guid.NewGuid().ToString("N")[..10]);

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

    private static void Executable(string path, string content)
    {
        File.WriteAllText(path, content.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private (int Code, string Output) Run(string file, IReadOnlyDictionary<string, string?> environment, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["HOME"] = Path.Combine(_root, "home");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(_root, "home", ".local", "share");
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(_root, "home", ".config");
        start.Environment["TREX_HOME"] = Path.Combine(_root, "data");
        start.Environment["DISPLAY"] = null;
        start.Environment["WAYLAND_DISPLAY"] = null;
        foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("The installer did not finish."); }
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>A package as the release publishes it for linux-x64, under the name the caller asks for.</summary>
    private string Package(string fileName)
    {
        var stage = Path.Combine(_root, "stage");
        var app = Directory.CreateDirectory(Path.Combine(stage, "trex")).FullName;
        Executable(Path.Combine(app, "trex"), "#!/bin/sh\n[ \"$1\" = version ] && echo \"T-Rex $(cat \"$(dirname \"$0\")/VERSION\") (fixture)\"\n");
        Executable(Path.Combine(app, "T-Rex"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(app, "VERSION"), "2.0.0\n");
        var package = Path.Combine(_root, fileName);
        Assert.Equal(0, Run("/bin/tar", new Dictionary<string, string?>(), "-czf", package, "-C", stage, "trex").Code);
        return package;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    [LinuxFact]
    public void A_profile_that_mentions_the_folder_only_in_a_comment_still_gets_the_export_line_and_a_shell_finds_trex()
    {
        var package = Package("trex-2.0.0-linux-x64.tar.gz");
        Directory.CreateDirectory(Path.Combine(_root, "home"));
        var bin = Path.Combine(_root, "home", ".local", "bin");
        var profile = Path.Combine(_root, "home", ".bashrc");
        // The folder is named, but not on PATH: a comment and a longer path that contains it must not count as an entry.
        File.WriteAllText(profile, $"# keep {bin} in mind\nexport PATH=\"{bin}2/bin:$PATH\"\n");

        var (code, output) = Run("/bin/sh", new Dictionary<string, string?> { ["SHELL"] = "/bin/bash", ["PATH"] = "/usr/bin:/bin" },
            Path.Combine(RepositoryRoot(), "install", "trex-install.sh"), "--package", package, "--sha256", Hash(package), "--no-launch");

        Assert.True(code == 0, output);
        Assert.Contains("Added " + bin + " to PATH", output);
        Assert.Contains("export PATH=\"" + bin + ":$PATH\"", File.ReadAllLines(profile));
        Assert.DoesNotContain("already on PATH", output);
        // A new shell reads the line and finds the command.
        var resolved = Run("/bin/bash", new Dictionary<string, string?> { ["PATH"] = "/usr/bin:/bin" }, "-c", $"PATH=/usr/bin:/bin; . \"{profile}\"; command -v trex");
        Assert.True(resolved.Code == 0, resolved.Output);
        Assert.Contains(bin, resolved.Output);
    }

    [LinuxFact]
    public void A_fish_user_gets_a_fish_startup_line_and_an_unknown_shell_is_told_the_line_to_add()
    {
        var package = Package("trex-2.0.0-linux-x64.tar.gz");
        var hash = Hash(package);
        var script = Path.Combine(RepositoryRoot(), "install", "trex-install.sh");
        var bin = Path.Combine(_root, "home", ".local", "bin");

        var fish = Run("/bin/sh", new Dictionary<string, string?> { ["SHELL"] = "/usr/bin/fish", ["PATH"] = "/usr/bin:/bin" },
            script, "--package", package, "--sha256", hash, "--no-launch");
        Assert.True(fish.Code == 0, fish.Output);
        var config = Path.Combine(_root, "home", ".config", "fish", "config.fish");
        Assert.True(File.Exists(config), fish.Output);
        Assert.Contains($"set -gx PATH \"{bin}\" $PATH", File.ReadAllLines(config));
        Assert.DoesNotContain("export PATH", File.ReadAllText(config));

        Directory.Delete(Path.Combine(_root, "home"), recursive: true);
        var ksh = Run("/bin/sh", new Dictionary<string, string?> { ["SHELL"] = "/bin/ksh", ["PATH"] = "/usr/bin:/bin" },
            script, "--package", package, "--sha256", hash, "--no-launch");
        Assert.True(ksh.Code == 0, ksh.Output);
        // No file it would never read is written; the exact line and the exact file are named, and the summary says the command is missing.
        Assert.Contains("does not edit the startup file of ksh", ksh.Output);
        Assert.Contains($"Add this line to your shell's startup file to use the trex command: export PATH=\"{bin}:$PATH\"", ksh.Output);
        Assert.Contains("The trex command is not on PATH yet", ksh.Output);
        Assert.False(File.Exists(Path.Combine(_root, "home", ".profile")));
    }

    [LinuxFact]
    public void A_failure_message_that_carries_a_tab_and_a_backslash_still_leaves_a_result_file_the_app_can_read()
    {
        var result = Path.Combine(_root, "data", "update-result.json");
        var missing = Path.Combine(_root, "no\tsuch\\package.tar.gz");
        var (code, output) = Run("/bin/sh", new Dictionary<string, string?> { ["SHELL"] = "/bin/bash", ["PATH"] = "/usr/bin:/bin" },
            Path.Combine(RepositoryRoot(), "install", "trex-install.sh"), "--package", missing, "--result-file", result, "--no-launch");

        Assert.NotEqual(0, code);
        Assert.Contains("Package not found", output);
        var written = JsonNode.Parse(File.ReadAllText(result))!;
        Assert.False(written["ok"]!.GetValue<bool>());
        Assert.Equal("download", written["failed_step"]!.GetValue<string>());
        var message = written["message"]!.GetValue<string>();
        Assert.Contains('\t', message);
        Assert.Contains('\\', message);
        Assert.Contains("Package not found", message);
    }

    [LinuxFact]
    public void A_release_that_carries_only_the_friendly_name_is_used_and_the_missing_package_message_names_both()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "stub")).FullName;
        var release = Path.Combine(_root, "release.json");
        // A release that publishes the package only under the friendly download name.
        File.WriteAllText(release, """
            {"tag_name":"v2.0.0","assets":[
              {"name":"T-Rex-linux-x64.tar.gz","browser_download_url":"https://example.invalid/releases/download/v2.0.0/T-Rex-linux-x64.tar.gz"},
              {"name":"SHA256SUMS.txt","browser_download_url":"https://example.invalid/releases/download/v2.0.0/SHA256SUMS.txt"}]}
            """);
        Executable(Path.Combine(bin, "curl"), """
            #!/bin/sh
            out=""; prev=""
            for arg in "$@"; do [ "$prev" = "-o" ] && out="$arg"; prev="$arg"; done
            case "$*" in
              *api.github.com*) cp "$STUB_RELEASE" "$out"; exit 0 ;;
            esac
            exit 22
            """);
        var script = Path.Combine(RepositoryRoot(), "install", "trex-install.sh");
        var environment = new Dictionary<string, string?> { ["SHELL"] = "/bin/bash", ["PATH"] = bin + ":/usr/bin:/bin", ["STUB_RELEASE"] = release };

        var friendly = Run("/bin/sh", environment, script, "--version", "2.0.0", "--no-launch");
        Assert.Contains("carries the package as T-Rex-linux-x64.tar.gz", friendly.Output);
        Assert.Contains("Download failed for T-Rex-linux-x64.tar.gz", friendly.Output);
        Assert.NotEqual(0, friendly.Code);

        // A release with neither name says which two names were looked for.
        File.WriteAllText(release, """{"tag_name":"v2.0.0","assets":[{"name":"trex-2.0.0-win-x64.zip","browser_download_url":"https://example.invalid/x.zip"}]}""");
        var missing = Run("/bin/sh", environment, script, "--version", "2.0.0", "--no-launch");
        Assert.NotEqual(0, missing.Code);
        Assert.Contains("has no package for linux-x64 (looked for trex-2.0.0-linux-x64.tar.gz and T-Rex-linux-x64.tar.gz)", missing.Output);
    }
}
