using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trex.Tests;

/// <summary>Runs only on macOS.</summary>
public sealed class MacFactAttribute : FactAttribute
{
    public MacFactAttribute() { if (!OperatingSystem.IsMacOS()) Skip = "Runs on macOS only."; }
}

/// <summary>
/// macOS: the real install/trex-install.sh against a fixture T-Rex.app package (small shell scripts in place of the programs), with
/// HOME pointing into a temporary folder so the install goes to a stubbed ~/Applications. It asserts the three behaviours the Windows
/// installer tests assert: an install that passes its version check, refusal of a package whose checksum does not match, and rollback
/// to the previous version when the new one does not answer.
/// </summary>
public sealed class InstallerScriptMacTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trex-tests", "installer-mac-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Home => Path.Combine(_root, "home");
    private string App => Path.Combine(Home, "Applications", "T-Rex.app");
    private string Marker => App + ".install.json";
    private string ResultFile => Path.Combine(_root, "data", "update-result.json");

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
        start.Environment["HOME"] = Home;
        start.Environment["TREX_HOME"] = Path.Combine(_root, "data");
        start.Environment["SHELL"] = "/bin/zsh";
        start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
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

    /// <summary>A T-Rex.app package as the release publishes it (trex-VERSION-osx-ARCH.zip). A broken package's trex does not answer.</summary>
    private (string Package, string Hash) Package(string version, bool broken = false)
    {
        var stage = Path.Combine(_root, "stage-" + version);
        var macos = Directory.CreateDirectory(Path.Combine(stage, "T-Rex.app", "Contents", "MacOS")).FullName;
        Executable(Path.Combine(macos, "trex"), broken
            ? "#!/bin/sh\nexit 3\n"
            : "#!/bin/sh\n[ \"$1\" = version ] && echo \"T-Rex $(cat \"$(dirname \"$0\")/VERSION\") (fixture)\"\n");
        Executable(Path.Combine(macos, "T-Rex"), "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(macos, "VERSION"), version + "\n");
        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        var package = Path.Combine(_root, $"trex-{version}-osx-{arch}.zip");
        var (code, output) = Run("/usr/bin/ditto", "-c", "-k", "--keepParent", Path.Combine(stage, "T-Rex.app"), package);
        Assert.True(code == 0, output);
        return (package, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant());
    }

    private (int Code, string Output) Install(string package, string hash) =>
        Run("/bin/sh", Path.Combine(RepositoryRoot(), "install", "trex-install.sh"), "--package", package, "--sha256", hash, "--no-launch", "--result-file", ResultFile);

    [MacFact]
    public void A_verified_package_installs_the_app_bundle_records_it_outside_the_bundle_and_links_the_commands()
    {
        var (package, hash) = Package("2.0.0");
        var (code, output) = Install(package, hash);
        Assert.True(code == 0, output);
        Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(App, "Contents", "MacOS", "VERSION")).Trim());
        Assert.Contains("\"product\":\"T-Rex\"", File.ReadAllText(Marker));
        Assert.Contains("\"version\":\"2.0.0\"", File.ReadAllText(Marker));
        Assert.True(JsonNode.Parse(File.ReadAllText(ResultFile))!["ok"]!.GetValue<bool>());
        var bin = Path.Combine(Home, ".local", "bin");
        Assert.Equal(Path.Combine(App, "Contents", "MacOS", "trex"), new FileInfo(Path.Combine(bin, "trex")).LinkTarget);
        Assert.Contains("export PATH=\"" + bin + ":$PATH\"", File.ReadAllText(Path.Combine(Home, ".zshrc")));
    }

    [MacFact]
    public void A_package_whose_checksum_does_not_match_is_refused_and_nothing_is_installed()
    {
        var (package, _) = Package("2.0.0");
        var (code, output) = Install(package, new string('0', 64));
        Assert.NotEqual(0, code);
        Assert.Contains("Checksum mismatch", output);
        Assert.False(Directory.Exists(App));
        Assert.False(File.Exists(Marker));
    }

    [MacFact]
    public void A_new_version_that_does_not_answer_is_rolled_back_to_the_previous_one()
    {
        var (good, goodHash) = Package("2.0.0");
        var first = Install(good, goodHash);
        Assert.True(first.Code == 0, first.Output);

        var (broken, brokenHash) = Package("2.1.0", broken: true);
        var (code, output) = Install(broken, brokenHash);
        Assert.NotEqual(0, code);
        Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(App, "Contents", "MacOS", "VERSION")).Trim());
        Assert.Contains("\"version\":\"2.0.0\"", File.ReadAllText(Marker));
        var result = JsonNode.Parse(File.ReadAllText(ResultFile))!;
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("check-new-version", result["failed_step"]!.GetValue<string>());
        Assert.Contains("Put the previous version back", output);
    }

    /// <summary>Installs with a stub codesign on PATH, so the signature check is exercised without a signed bundle.</summary>
    private (int Code, string Output) InstallWithStubCodesign(string package, string hash, bool signed)
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "stub")).FullName;
        Executable(Path.Combine(bin, "codesign"), signed
            ? "#!/bin/sh\necho \"Authority=Developer ID Application: T-Rex (TEAMID)\" >&2\nexit 0\n"
            : "#!/bin/sh\necho \"code object is not signed at all\" >&2\nexit 1\n");
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { Path.Combine(RepositoryRoot(), "install", "trex-install.sh"), "--package", package, "--sha256", hash, "--no-launch", "--result-file", ResultFile })
            start.ArgumentList.Add(argument);
        start.Environment["HOME"] = Home;
        start.Environment["TREX_HOME"] = Path.Combine(_root, "data");
        start.Environment["SHELL"] = "/bin/zsh";
        start.Environment["PATH"] = bin + ":/usr/bin:/bin:/usr/sbin:/sbin";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [MacFact]
    public void A_Developer_ID_signed_bundle_ends_with_a_plain_success_line_and_only_an_unsigned_one_gets_the_gatekeeper_warning()
    {
        var (package, hash) = Package("2.0.0");

        var signed = InstallWithStubCodesign(package, hash, signed: true);
        Assert.True(signed.Code == 0, signed.Output);
        Assert.Contains("T-Rex.app is signed with a Developer ID", signed.Output);
        Assert.DoesNotContain("right-click > Open", signed.Output);

        Directory.Delete(App, recursive: true);
        File.Delete(Marker);
        var unsigned = InstallWithStubCodesign(package, hash, signed: false);
        Assert.True(unsigned.Code == 0, unsigned.Output);
        Assert.Contains("not signed with a Developer ID", unsigned.Output);
        Assert.Contains("right-click > Open", unsigned.Output);
    }
}
