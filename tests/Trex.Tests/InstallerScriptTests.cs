using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// Runs install/trex-install.ps1 (and the AGEX installer from commit 58775f2, which existing AGEX installs still run) in Windows
/// PowerShell against small fixture packages in a temporary folder. The fixture programs stand in for trex.exe and T-Rex.exe:
/// "trex version" prints the package version, and the desktop program writes the ready file the health check waits for.
/// Every run uses a temporary install folder, profile folder, Start Menu folder and PATH variable; nothing of the real
/// installation is read or changed.
/// </summary>
public sealed class InstallerScriptTests : IDisposable
{
    private const string FixtureSource = """
        using System;
        using System.Diagnostics;
        using System.IO;
        using System.Threading;
        public static class InstallerFixture
        {
            public static int Main(string[] args)
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                string dir = Path.GetDirectoryName(exe);
                string name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                string version = File.ReadAllText(Path.Combine(dir, "VERSION")).Trim();
                string modeFile = Path.Combine(dir, "fixture-mode.txt");
                string mode = File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim() : "";
                if (name == "trex" || name == "agex")
                {
                    if (args.Length > 0 && args[0] == "version") { Console.WriteLine("T-Rex " + (mode == "bad-version" ? "0.0.1" : version) + " (fixture)"); return 0; }
                    return 2;
                }
                if (mode == "crash") return 3;
                string home = Environment.GetEnvironmentVariable("TREX_HOME");
                if (!String.IsNullOrEmpty(home))
                {
                    string folder = Path.Combine(Path.Combine(home, "cache"), "updates");
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, "ready.json"), "{\"pid\": " + Process.GetCurrentProcess().Id + ", \"version\": \"" + version + "\"}");
                }
                Thread.Sleep(4000);
                return 0;
            }
        }
        """;

    private static readonly Lazy<string> FixtureExe = new(CompileFixture);
    private readonly string _root;
    private readonly string _localAppData;
    private readonly string _home;
    private readonly string _shortcuts;
    private readonly string _installDir;
    private readonly string _legacyDir;
    private readonly List<string> _pathVariables = [];
    private readonly List<string> _denied = [];

    public InstallerScriptTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trex-tests", "installer-" + Guid.NewGuid().ToString("N")[..10]);
        _localAppData = Directory.CreateDirectory(Path.Combine(_root, "local")).FullName;
        _home = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        _shortcuts = Directory.CreateDirectory(Path.Combine(_root, "start-menu")).FullName;
        _installDir = Path.Combine(_localAppData, "Apps", "T-Rex");
        _legacyDir = Path.Combine(_localAppData, "Apps", "AGEX");
    }

    public void Dispose()
    {
        foreach (var variable in _pathVariables) Environment.SetEnvironmentVariable(variable, null, EnvironmentVariableTarget.User);
        foreach (var path in _denied) Allow(path);
        StopFixtures();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string Installer => Path.Combine(RepositoryRoot(), "install", "trex-install.ps1");
    private static string AgexInstaller => Path.Combine(AppContext.BaseDirectory, "Fixtures", "agex-install-58775f2.ps1");

    private static string CompileFixture()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "trex-tests", "installer-fixture-" + Guid.NewGuid().ToString("N")[..10])).FullName;
        var source = Path.Combine(folder, "fixture.cs");
        var exe = Path.Combine(folder, "fixture.exe");
        File.WriteAllText(source, FixtureSource);
        var (code, output) = RunPowerShell(["-Command", "Add-Type -Path $env:FIXTURE_SOURCE -OutputAssembly $env:FIXTURE_EXE -OutputType ConsoleApplication"],
            new() { ["FIXTURE_SOURCE"] = source, ["FIXTURE_EXE"] = exe });
        Assert.True(code == 0 && File.Exists(exe), "The installer fixture program did not compile: " + output);
        return exe;
    }

    private static (int Code, string Output) RunPowerShell(IEnumerable<string> arguments, Dictionary<string, string?>? environment = null)
    {
        if (!File.Exists(WindowsPowerShell51FactAttribute.Path))
            throw new InvalidOperationException("Missing prerequisite: Windows PowerShell 5.1 is not installed at " + WindowsPowerShell51FactAttribute.Path + ".");
        var start = new ProcessStartInfo(WindowsPowerShell51FactAttribute.Path)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass" }.Concat(arguments)) start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? [])
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value;
        }
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("The installer did not finish: " + stdout.Result); }
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private (int Code, string Output) Install(params string[] arguments) => RunScript(Installer, arguments);

    private (int Code, string Output) RunScript(string script, IEnumerable<string> arguments) =>
        RunPowerShell(new[] { "-File", script }.Concat(arguments), new()
        {
            ["TREX_HOME"] = _home, ["LOCALAPPDATA"] = _localAppData, ["TIREX_HOME"] = null, ["AGEX_HOME"] = Path.Combine(_root, "agex-data"),
            // T-Rex's installer runs with the test host's module path: under PowerShell 7 (the release build and CI run the tests there),
            // Windows PowerShell inherits PowerShell 7's module path and has no Get-FileHash. The installer must not depend on such
            // commands. The AGEX installer cannot change, so it runs with Windows PowerShell's own default path.
            ["PSModulePath"] = script.EndsWith("trex-install.ps1", StringComparison.OrdinalIgnoreCase) ? Environment.GetEnvironmentVariable("PSModulePath") : null,
        });

    [Fact]
    public void The_updater_starts_Windows_PowerShell_without_an_inherited_module_path()
    {
        var previous = Environment.GetEnvironmentVariable("PSModulePath");
        try
        {
            Environment.SetEnvironmentVariable("PSModulePath", @"C:\Program Files\PowerShell\7\Modules");
            var start = UpdateService.InstallerStartInfo("powershell.exe", ["-File", "x.ps1"]);
            Assert.False(start.Environment.ContainsKey("PSModulePath"));
            Assert.False(start.UseShellExecute);
            Assert.Equal(["-File", "x.ps1"], start.ArgumentList);
        }
        finally { Environment.SetEnvironmentVariable("PSModulePath", previous); }
    }

    /// <summary>A package folder with the fixture under the given program names, a VERSION file and an optional fixture mode.</summary>
    private string Folder(string name, string version, string? mode = null, params string[] programs)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "packages", name)).FullName;
        foreach (var program in programs.Length > 0 ? programs : ["trex.exe", "T-Rex.exe"]) File.Copy(FixtureExe.Value, Path.Combine(folder, program), overwrite: true);
        File.WriteAllText(Path.Combine(folder, "VERSION"), version + "\n");
        if (mode is not null) File.WriteAllText(Path.Combine(folder, "fixture-mode.txt"), mode);
        return folder;
    }

    private string Zip(string folder, string fileName)
    {
        var zip = Path.Combine(_root, fileName);
        File.Delete(zip);
        ZipFile.CreateFromDirectory(folder, zip);
        return zip;
    }

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>An installed copy of version 1.0.0 in the install folder, with its install record.</summary>
    private void InstallPrevious(string product = "T-Rex", string? folder = null)
    {
        folder ??= _installDir;
        var package = Folder("previous-" + Guid.NewGuid().ToString("N")[..6], "1.0.0");
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        Directory.Move(package, folder);
        File.WriteAllText(Path.Combine(folder, "install.json"), "{\"product\": \"" + product + "\", \"version\": \"1.0.0\"}");
    }

    private string ResultFile => Path.Combine(_home, "cache", "updates", "update-result.json");
    private string ReadyFile => Path.Combine(_home, "cache", "updates", "ready.json");
    private string LogFile => Path.Combine(_home, "logs", "update-2.0.0.log");

    private string[] UpdaterArguments(string zip, params string[] extra) =>
    [
        "-Package", zip, "-ExpectedSha256", Sha256(zip), "-InstallDir", _installDir, "-ResultFile", ResultFile, "-LogFile", LogFile,
        "-ReadyFile", ReadyFile, "-ReadyTimeoutSeconds", "60", "-ShortcutFolder", _shortcuts, "-NoPath", .. extra,
    ];

    private JsonNode Result() => JsonNode.Parse(File.ReadAllText(ResultFile).TrimStart('﻿'))!;

    private static string InstalledVersion(string folder) => File.ReadAllText(Path.Combine(folder, "VERSION")).Trim();

    private void StopFixtures()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is not null && path.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) { process.Kill(); process.WaitForExit(5000); }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            finally { process.Dispose(); }
        }
    }

    /// <summary>A process id that no longer runs: the updater passes the id of the app it closed.</summary>
    private static int ExitedProcessId()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit") { UseShellExecute = false, CreateNoWindow = true })!;
        process.WaitForExit();
        return process.Id;
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline) { if (condition()) return true; Thread.Sleep(200); }
        return condition();
    }

    private static string Sid => WindowsIdentity.GetCurrent().User!.Value;

    /// <summary>Denies this user deleting the file and the folder's children, so removing the folder fails while it can still be moved.</summary>
    private void DenyDelete(string folder, string file)
    {
        RunIcacls(folder, "/deny", "*" + Sid + ":(DC)");
        RunIcacls(file, "/deny", "*" + Sid + ":(D)");
        _denied.Add(file);
        _denied.Add(folder);
    }

    private static void Allow(string path)
    {
        if (Path.Exists(path)) RunIcacls(path, "/remove:d", "*" + Sid);
    }

    private static void RunIcacls(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    [WindowsPowerShell51Fact]
    public void An_update_replaces_the_previous_version_starts_the_new_one_and_records_success()
    {
        InstallPrevious();
        var zip = Zip(Folder("new", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var (code, output) = Install(UpdaterArguments(zip, "-WaitForExit", ExitedProcessId().ToString()));
        Assert.True(code == 0, output);
        Assert.Equal("2.0.0", InstalledVersion(_installDir));
        var result = Result();
        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal("2.0.0", result["version"]!.GetValue<string>());
        Assert.Null(result["previous_dir"]);
        Assert.Equal(LogFile, result["log_path"]!.GetValue<string>());
        // The health check saw the new T-Rex write its ready file.
        Assert.Contains("\"2.0.0\"", File.ReadAllText(ReadyFile));
        Assert.Contains("The new version is running", File.ReadAllText(LogFile));
        // The agex command forwards to trex; the install record is T-Rex's; the Start Menu shortcut points at T-Rex.
        Assert.Contains("agex is now trex", File.ReadAllText(Path.Combine(_installDir, "agex.cmd")));
        Assert.Contains("\"T-Rex\"", File.ReadAllText(Path.Combine(_installDir, "install.json")));
        Assert.True(File.Exists(Path.Combine(_shortcuts, "T-Rex.lnk")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(_installDir)!, ".trex-*"));
    }

    [WindowsPowerShell51Fact]
    public void A_new_version_that_closes_at_start_is_rolled_back_and_the_previous_version_is_started_again()
    {
        InstallPrevious();
        var zip = Zip(Folder("crash", "2.0.0", "crash"), "trex-2.0.0-win-x64.zip");
        var (code, output) = Install(UpdaterArguments(zip, "-WaitForExit", ExitedProcessId().ToString()));
        Assert.True(code == 1, output);
        Assert.Equal("1.0.0", InstalledVersion(_installDir));
        var result = Result();
        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("health-check", result["failed_step"]!.GetValue<string>());
        Assert.Contains("closed right after it started", result["message"]!.GetValue<string>());
        Assert.Equal(_installDir, result["previous_dir"]!.GetValue<string>());
        // The previous version opens again (it reads the result and shows the failure).
        Assert.True(WaitFor(() => File.Exists(ReadyFile) && File.ReadAllText(ReadyFile).Contains("\"1.0.0\""), TimeSpan.FromSeconds(30)), output);
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(_installDir)!, ".trex-*"));
        var (title, text) = UpdateHandoff.Describe(new UpdateOutcome(false, "2.0.0", "health-check", result["message"]!.GetValue<string>(), LogFile, _installDir), "1.0.0", "https://example.test/releases");
        Assert.Contains("did not finish", title);
        Assert.Contains(LogFile, text);
    }

    [WindowsPowerShell51Fact]
    public void A_new_version_that_reports_the_wrong_version_is_rolled_back_before_it_starts()
    {
        InstallPrevious();
        var zip = Zip(Folder("bad", "2.0.0", "bad-version"), "trex-2.0.0-win-x64.zip");
        var (code, output) = Install(UpdaterArguments(zip, "-NoLaunch"));
        Assert.True(code == 1, output);
        Assert.Equal("1.0.0", InstalledVersion(_installDir));
        Assert.Equal("check-new-version", Result()["failed_step"]!.GetValue<string>());
        Assert.False(File.Exists(ReadyFile));
    }

    [WindowsPowerShell51Fact]
    public void A_tampered_package_is_refused_before_anything_changes()
    {
        InstallPrevious();
        var zip = Zip(Folder("tampered", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var arguments = UpdaterArguments(zip, "-NoLaunch");
        arguments[Array.IndexOf(arguments, "-ExpectedSha256") + 1] = new string('0', 64);
        var (code, output) = Install(arguments);
        Assert.True(code == 1, output);
        Assert.Equal("1.0.0", InstalledVersion(_installDir));
        Assert.Equal("verify", Result()["failed_step"]!.GetValue<string>());
        Assert.Contains("Checksum mismatch", Result()["message"]!.GetValue<string>());
    }

    [WindowsPowerShell51Fact]
    public void A_previous_version_that_cannot_be_removed_is_kept_without_failing_and_cleaned_later()
    {
        InstallPrevious();
        var data = Directory.CreateDirectory(Path.Combine(_installDir, "data")).FullName;
        var locked = Path.Combine(data, "locked.dat");
        File.WriteAllText(locked, "x");
        DenyDelete(data, locked);
        var zip = Zip(Folder("new", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var (code, output) = Install(UpdaterArguments(zip, "-NoLaunch"));
        Assert.True(code == 0, output);
        Assert.Equal("2.0.0", InstalledVersion(_installDir));
        var result = Result();
        Assert.True(result["ok"]!.GetValue<bool>());
        var kept = result["previous_dir"]!.GetValue<string>();
        Assert.StartsWith(".trex-old-", Path.GetFileName(kept));
        Assert.True(Directory.Exists(kept));
        Assert.Contains("is removed on a later start", output);

        // Next start: once the file is no longer held, the app removes the leftover.
        var movedData = Path.Combine(kept, "data");
        Allow(Path.Combine(movedData, "locked.dat"));
        Allow(movedData);
        Assert.Equal(1, UpdateHandoff.CleanLeftovers(_installDir));
        Assert.False(Directory.Exists(kept));
    }

    [WindowsPowerShell51Fact]
    public void Path_gains_the_install_folder_and_loses_only_owned_AGEX_folders()
    {
        var variable = "TREX_TEST_PATH_" + Guid.NewGuid().ToString("N")[..8];
        _pathVariables.Add(variable);
        InstallPrevious("AGEX", _legacyDir);
        var unownedAgex = Directory.CreateDirectory(Path.Combine(_root, "other", "AGEX")).FullName;
        var unrelated = Path.Combine(_root, "tools");
        Environment.SetEnvironmentVariable(variable, string.Join(';', unrelated, _legacyDir + "\\", Path.Combine(_legacyDir, "bin"), unownedAgex, Path.Combine(_installDir, "bin")), EnvironmentVariableTarget.User);
        var zip = Zip(Folder("new", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var arguments = UpdaterArguments(zip, "-NoLaunch", "-PathVariable", variable, "-LegacyDir", _legacyDir).Where(argument => argument != "-NoPath").ToArray();
        var (code, output) = Install(arguments);
        Assert.True(code == 0, output);
        Assert.Equal([unrelated, unownedAgex, _installDir], Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User)!.Split(';'));
        Assert.False(Directory.Exists(_legacyDir));
        Assert.True(Directory.Exists(unownedAgex));
    }

    [WindowsPowerShell51Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Install_and_uninstall_keep_variable_references_in_the_user_path_unexpanded()
    {
        var variable = "TREX_TEST_PATH_" + Guid.NewGuid().ToString("N")[..8];
        _pathVariables.Add(variable);
        string[] references = [@"%USERPROFILE%\.local\bin", @"%LOCALAPPDATA%\Programs\tool", @"%APPDATA%\npm"];
        var original = string.Join(';', references);
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Environment"))
            key.SetValue(variable, original, Microsoft.Win32.RegistryValueKind.ExpandString);

        var zip = Zip(Folder("new", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var arguments = UpdaterArguments(zip, "-NoLaunch", "-PathVariable", variable).Where(argument => argument != "-NoPath").ToArray();
        var (code, output) = Install(arguments);
        Assert.True(code == 0, output);
        var (installed, kind) = RawUserValue(variable);
        Assert.Equal(original + ";" + _installDir, installed);
        Assert.Equal(Microsoft.Win32.RegistryValueKind.ExpandString, kind);

        (code, output) = Install("-Uninstall", "-InstallDir", _installDir, "-PathVariable", variable, "-ShortcutFolder", _shortcuts);
        Assert.True(code == 0, output);
        (installed, kind) = RawUserValue(variable);
        Assert.Equal(original, installed);
        Assert.Equal(Microsoft.Win32.RegistryValueKind.ExpandString, kind);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (string? Value, Microsoft.Win32.RegistryValueKind Kind) RawUserValue(string name)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment")!;
        var value = (string?)key.GetValue(name, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
        return (value, value is null ? Microsoft.Win32.RegistryValueKind.Unknown : key.GetValueKind(name));
    }

    [WindowsPowerShell51Fact]
    public void An_invalid_path_variable_name_is_refused()
    {
        var zip = Zip(Folder("new", "2.0.0"), "trex-2.0.0-win-x64.zip");
        var (code, output) = Install(UpdaterArguments(zip, "-NoLaunch", "-PathVariable", "Path;x"));
        Assert.True(code == 1, output);
        Assert.Contains("Invalid PATH variable name", output);
    }

    [WindowsPowerShell51Fact]
    public void The_AGEX_installer_stops_on_a_plain_T_Rex_package_as_AGEX_installs_saw_it()
    {
        var zip = Zip(Folder("plain", "2.0.0"), "agex-2.0.0-win-x64.zip");
        var agexDir = Path.Combine(_localAppData, "Programs", "AGEX");
        var (code, output) = RunScript(AgexInstaller, ["-Package", zip, "-ExpectedSha256", Sha256(zip), "-InstallDir", agexDir, "-NoPath", "-NoShortcut", "-NoLaunch"]);
        Assert.Equal(1, code);
        Assert.Contains("The package does not contain agex.exe.", output);
    }

    [WindowsPowerShell51Fact]
    public void The_AGEX_installer_accepts_the_compatibility_package_and_T_Rex_then_moves_the_install_to_its_own_folder()
    {
        // The package T-Rex publishes as agex-<version>-win-<arch>.zip (tools/New-CompatPackage.ps1 builds it from the app folder).
        var app = Folder("app", "2.0.0");
        Directory.CreateDirectory(Path.Combine(app, "install"));
        File.Copy(Installer, Path.Combine(app, "install", "trex-install.ps1"));
        var output = Path.Combine(_root, "dist");
        var (packed, packOutput) = RunPowerShell(["-File", Path.Combine(RepositoryRoot(), "tools", "New-CompatPackage.ps1"), "-AppFolder", app, "-Runtime", "win-x64", "-Version", "2.0.0", "-Output", output]);
        Assert.True(packed == 0, packOutput);
        var zip = Path.Combine(output, "agex-2.0.0-win-x64.zip");
        using (var archive = ZipFile.OpenRead(zip))
        {
            var names = archive.Entries.Select(entry => entry.FullName.Replace('\\', '/')).ToHashSet();
            foreach (var entry in new[] { "agex.exe", "AgexDesktop.exe", "trex.exe", "T-Rex.exe", "VERSION", "install/trex-install.ps1" }) Assert.Contains(entry, names);
        }

        // The AGEX installer that AGEX 2.x runs for "Install now" (unchanged, from commit 58775f2).
        var (code, agexOutput) = RunScript(AgexInstaller, ["-Package", zip, "-ExpectedSha256", Sha256(zip), "-InstallDir", _legacyDir, "-NoPath", "-NoShortcut", "-NoLaunch"]);
        Assert.True(code == 0, agexOutput);
        Assert.Contains("AGEX is installed.", agexOutput);
        Assert.True(File.Exists(Path.Combine(_legacyDir, "AgexDesktop.exe")));
        // What T-Rex sees on its first start from that folder: an AGEX install of this package, which it moves.
        Assert.True(UpdateService.NeedsLegacyMigration(Trex.Core.Platform.OsKind.Windows, _legacyDir, new TrexPathsFor(_home).Paths));

        var (moved, moveOutput) = RunScript(Path.Combine(_legacyDir, "install", "trex-install.ps1"),
            ["-FromFolder", _legacyDir, "-InstallDir", _installDir, "-ResultFile", ResultFile, "-LogFile", LogFile, "-ShortcutFolder", _shortcuts, "-NoPath", "-NoLaunch"]);
        Assert.True(moved == 0, moveOutput);
        Assert.True(Result()["ok"]!.GetValue<bool>());
        Assert.Equal("2.0.0", InstalledVersion(_installDir));
        Assert.True(File.Exists(Path.Combine(_installDir, "agex.cmd")));
        Assert.False(File.Exists(Path.Combine(_installDir, "agex.exe")));
        Assert.False(File.Exists(Path.Combine(_installDir, "AgexDesktop.exe")));
        Assert.Contains("\"T-Rex\"", File.ReadAllText(Path.Combine(_installDir, "install.json")));
        Assert.False(Directory.Exists(_legacyDir));
        // The profile folder is never part of a move.
        Assert.True(Directory.Exists(_home));
    }

    [WindowsPowerShell51Fact]
    public void A_folder_without_an_install_record_is_never_moved()
    {
        var foreign = Folder("foreign", "2.0.0");
        var (code, output) = Install("-FromFolder", foreign, "-InstallDir", _installDir, "-ResultFile", ResultFile, "-NoPath", "-NoShortcut", "-NoLaunch");
        Assert.True(code == 1, output);
        Assert.Contains("is not an AGEX or T-Rex installation", Result()["message"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(foreign, "trex.exe")));
        Assert.False(Directory.Exists(_installDir));
    }

    private sealed class TrexPathsFor(string home)
    {
        public Trex.Core.Platform.AppPaths Paths { get; } = Trex.Core.Platform.PlatformFactory.Create(home).Paths;
    }
}
