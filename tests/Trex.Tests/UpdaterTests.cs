using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// The in-app update flow: the release's own installer (checked against the signed checksum list), the signature check during the update
/// check, the installer command line, and the files the app and the installer share (result, pending note, ready file, leftovers).
/// </summary>
public sealed class UpdaterTests
{
    private const string Version = "9.9.9";

    private static string ReleaseJson(params string[] names) => new JsonObject
    {
        ["tag_name"] = "v" + Version,
        ["prerelease"] = false,
        ["body"] = "notes",
        ["assets"] = new JsonArray(names.Select(name => (JsonNode)new JsonObject
        {
            ["name"] = name, ["browser_download_url"] = "https://example.test/download/" + name, ["size"] = 10,
        }).ToArray()),
    }.ToJsonString();

    private static string Sums(params (string Name, byte[] Content)[] files) =>
        string.Concat(files.Select(file => Convert.ToHexString(SHA256.HashData(file.Content)).ToLowerInvariant() + "  " + file.Name + "\n"));

    /// <summary>Answers by the last path segment; the release list for the API call.</summary>
    private sealed class Files(Dictionary<string, byte[]> files, string release) : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var name = request.RequestUri!.Segments[^1];
            Requested.Add(name);
            var body = request.RequestUri.Host == "api.github.com" ? Encoding.UTF8.GetBytes("[" + release + "]")
                : files.TryGetValue(name, out var content) ? content : null;
            return Task.FromResult(body is null ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    [Fact]
    public async Task The_check_verifies_the_signature_and_an_invalid_one_withdraws_the_offer_with_the_reason()
    {
        // Before: the check looked only at which files the release listed, so a release with any .sig file was offered as signed.
        using var sandbox = new Sandbox("update-signature");
        var package = UpdateService.PackageName(Version, sandbox.Platform.RuntimeId);
        var sums = Encoding.UTF8.GetBytes(Sums((package, [1, 2, 3])));
        var handler = new Files(new() { ["SHA256SUMS.txt"] = sums, ["SHA256SUMS.txt.sig"] = RandomNumberGenerator.GetBytes(72) },
            ReleaseJson(package, "SHA256SUMS.txt", "SHA256SUMS.txt.sig"));
        using var http = new HttpClient(handler);
        var info = await new UpdateService(sandbox.Platform, http: http).CheckAsync(CancellationToken.None);
        Assert.Contains("SHA256SUMS.txt.sig", handler.Requested);
        Assert.Equal(ReleaseSignatureState.Invalid, info.SignatureState);
        Assert.False(info.Available);
        Assert.Contains("does not match the T-Rex release key", info.Message);
    }

    [Fact]
    public void A_verified_signature_is_named_in_the_message_and_a_missing_one_is_reported_as_missing()
    {
        var info = new UpdateInfo(true, "1.0.0", Version, "", null, null, null, "T-Rex 9.9.9 is available.");
        var verified = UpdateService.WithSignature(info, ReleaseSignatureState.Verified);
        Assert.True(verified.Available);
        Assert.Contains("signature was verified with the T-Rex release key", verified.Message);
        var release = JsonDocument.Parse(ReleaseJson(UpdateService.PackageName(Version, "win-x64"), "SHA256SUMS.txt")).RootElement;
        var unsigned = UpdateService.Evaluate(release, "1.0.0", "win-x64");
        Assert.Equal(ReleaseSignatureState.Missing, unsigned.SignatureState);
        Assert.False(unsigned.Available);
    }

    [Theory]
    [InlineData("win-x64", "trex-install.ps1")]
    [InlineData("win-arm64", "trex-install.ps1")]
    [InlineData("osx-arm64", "trex-install.sh")]
    [InlineData("linux-x64", "trex-install.sh")]
    public void The_release_installer_for_each_runtime_is_found(string runtimeId, string installer)
    {
        var release = JsonDocument.Parse(ReleaseJson(UpdateService.PackageName(Version, runtimeId), "SHA256SUMS.txt", "SHA256SUMS.txt.sig", "trex-install.ps1", "trex-install.sh")).RootElement;
        var info = UpdateService.Evaluate(release, "1.0.0", runtimeId);
        Assert.Equal(installer, info.Installer?.Name);
    }

    [Fact]
    public async Task A_release_installer_that_does_not_match_the_signed_checksums_is_refused_and_a_matching_one_is_kept()
    {
        using var sandbox = new Sandbox("update-installer");
        var script = Encoding.UTF8.GetBytes("Write-Host 'installer'\n");
        var asset = new ReleaseAsset("trex-install.ps1", new Uri("https://example.test/download/trex-install.ps1"), script.Length);
        using var http = new HttpClient(new Files(new() { ["trex-install.ps1"] = script }, "{}"));
        var updates = new UpdateService(sandbox.Platform, http: http);
        var folder = Path.Combine(sandbox.Root, "updates");

        var tampered = Sums(("trex-install.ps1", Encoding.UTF8.GetBytes("something else")));
        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadInstallerAsync(asset, tampered, folder, CancellationToken.None));
        Assert.Contains("does not match the signed checksum list", refused.Message);
        Assert.False(File.Exists(Path.Combine(folder, "trex-install.ps1")));

        var unlisted = await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadInstallerAsync(asset, Sums(("other.zip", [1])), folder, CancellationToken.None));
        Assert.Contains("is not listed", unlisted.Message);

        var path = await updates.DownloadInstallerAsync(asset, Sums(("trex-install.ps1", script)), folder, CancellationToken.None);
        Assert.Equal(script, File.ReadAllBytes(path));
    }

    [Fact]
    public void The_installer_command_waits_for_this_process_and_names_the_result_log_ready_files_and_the_install_folder()
    {
        var update = new DownloadedUpdate("C:/u/trex-9.9.9-win-x64.zip", Version, true) { Sha256 = "ab" };
        var (windows, arguments) = UpdateService.InstallerCommand(OsKind.Windows, "C:/u/trex-install.ps1", update, "C:/Apps/T-Rex", 4242, "C:/r.json", "C:/l.log", "C:/ready.json");
        Assert.EndsWith("powershell.exe", windows, StringComparison.OrdinalIgnoreCase);
        string After(IReadOnlyList<string> list, string flag) => list[list.ToList().IndexOf(flag) + 1];
        Assert.Equal("C:/u/trex-install.ps1", After(arguments, "-File"));
        Assert.Equal("4242", After(arguments, "-WaitForExit"));
        Assert.Equal("ab", After(arguments, "-ExpectedSha256"));
        Assert.Equal("C:/r.json", After(arguments, "-ResultFile"));
        Assert.Equal("C:/l.log", After(arguments, "-LogFile"));
        Assert.Equal("C:/ready.json", After(arguments, "-ReadyFile"));
        Assert.Equal("C:/Apps/T-Rex", After(arguments, "-InstallDir"));
        Assert.Contains("Hidden", arguments);

        var (unix, unixArguments) = UpdateService.InstallerCommand(OsKind.Linux, "/u/trex-install.sh", update, null, 7, "/r.json", "/l.log", "/ready.json");
        Assert.Equal("/bin/sh", unix);
        Assert.Equal("/u/trex-install.sh", unixArguments[0]);
        Assert.Equal("7", After(unixArguments, "--wait-pid"));
        Assert.Equal("/r.json", After(unixArguments, "--result-file"));
        Assert.Equal("/ready.json", After(unixArguments, "--ready-file"));
        Assert.DoesNotContain("--install-dir", unixArguments);
    }

    [NonWindowsTheory]
    [InlineData("/Users/a/Applications/T-Rex.app/Contents/MacOS/", OsKind.MacOS, "/Users/a/Applications/T-Rex.app")]
    [InlineData("/home/a/.local/share/trex/app/", OsKind.Linux, "/home/a/.local/share/trex/app")]
    public void The_install_folder_is_the_bundle_on_macOS_and_the_program_folder_elsewhere(string baseDirectory, OsKind os, string expected)
    {
        Assert.Equal(expected, UpdateService.InstallFolder(os, baseDirectory));
    }

    [Fact]
    public async Task The_result_a_stand_in_installer_writes_is_shown_once_on_the_next_start()
    {
        using var sandbox = new Sandbox("update-start");
        var windows = OperatingSystem.IsWindows();
        // A stand-in installer: it records a result where the app told it to, as the real one does when it finishes. It writes that result only
        // after the test asks for it (a "<result>.go" file), so "the installer has not finished yet" is a fact and not a matter of timing: a
        // loaded machine used to let the script finish before the first assertion ran.
        var script = Path.Combine(sandbox.Root, windows ? "trex-install.ps1" : "trex-install.sh");
        File.WriteAllText(script, windows
            ? "param($Package, $ExpectedSha256, $WaitForExit, $ResultFile, $LogFile, $ReadyFile, $InstallDir)\n" +
              "Set-Content -LiteralPath $LogFile -Value 'log'\n" +
              "$i = 0\n" +
              "while (-not (Test-Path -LiteralPath ($ResultFile + '.go')) -and $i -lt 6000) { Start-Sleep -Milliseconds 10; $i++ }\n" +
              "[IO.File]::WriteAllText($ResultFile, '{\"ok\": false, \"version\": \"9.9.9\", \"failed_step\": \"health-check\", \"message\": \"The new version closed right after it started.\", \"log_path\": \"' + $LogFile.Replace('\\', '\\\\') + '\", \"previous_dir\": null}')\n"
            : "while [ $# -gt 0 ]; do case \"$1\" in --result-file) R=\"$2\"; shift 2;; --log-file) L=\"$2\"; shift 2;; *) shift;; esac; done\n" +
              "echo log > \"$L\"\n" +
              "i=0; while [ ! -f \"$R.go\" ] && [ $i -lt 6000 ]; do sleep 0.01; i=$((i+1)); done\n" +
              "printf '{\"ok\": false, \"version\": \"9.9.9\", \"failed_step\": \"health-check\", \"message\": \"The new version closed right after it started.\", \"log_path\": \"%s\", \"previous_dir\": null}' \"$L\" > \"$R\"\n");
        var package = Path.Combine(sandbox.Root, "trex-9.9.9-x.zip");
        File.WriteAllBytes(package, [1]);
        var updates = new UpdateService(sandbox.Platform);
        var launch = updates.StartInstaller(new DownloadedUpdate(package, Version, true) { Sha256 = "00", InstallerPath = script });
        Assert.True(launch.ScriptFromRelease);
        Assert.Equal(UpdateHandoff.ResultPath(sandbox.Platform.Paths), launch.ResultPath);
        Assert.Equal(UpdateHandoff.LogPath(sandbox.Platform.Paths, Version), launch.LogPath);
        // The stand-in has written its log and is waiting for this file, so no result exists yet whatever the machine is doing.
        Assert.True(UpdateHandoff.IsRunPending(sandbox.Platform.Paths));
        Assert.False(File.Exists(launch.ResultPath));

        File.WriteAllText(launch.ResultPath + ".go", "go");
        var outcome = await UpdateHandoff.WaitForOutcomeAsync(sandbox.Platform.Paths, TrexInfo.Version, TimeSpan.FromSeconds(60), null, CancellationToken.None);
        Assert.NotNull(outcome);
        Assert.False(outcome!.Ok);
        var (title, text) = UpdateHandoff.Describe(outcome, TrexInfo.Version, "https://github.com/Abdullah-Dawoud/T-rex/releases/tag/v9.9.9");
        Assert.Equal("The update to T-Rex 9.9.9 did not finish", title);
        Assert.Contains("waiting for the new version to open", text);
        Assert.Contains("The new version closed right after it started", text);
        Assert.Contains("releases/tag/v9.9.9", text);
        Assert.Contains("Log: " + launch.LogPath, text);
        // The result stays on disk until it has been shown, then it is acknowledged and reported once.
        Assert.True(File.Exists(launch.ResultPath));
        UpdateHandoff.Acknowledge(sandbox.Platform.Paths);
        Assert.False(File.Exists(launch.ResultPath));
        Assert.Null(UpdateHandoff.TakeOutcome(sandbox.Platform.Paths, TrexInfo.Version));
    }

    /// <summary>
    /// The real installer script of this platform, started with the command the app builds. A wrong checksum stops it before it
    /// changes anything, so this covers the argument names, the wait for the app's process, the exit code and the result and log files.
    /// </summary>
    [Fact]
    public void The_real_installer_accepts_the_apps_command_and_records_why_it_refused_a_package()
    {
        using var sandbox = new Sandbox("update-real");
        var os = sandbox.Platform.Os;
        var windows = os == OsKind.Windows;
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        var script = Path.Combine(repository!.FullName, "install", windows ? "trex-install.ps1" : "trex-install.sh");
        var package = Path.Combine(sandbox.Root, "trex-9.9.9-x.zip");
        File.WriteAllBytes(package, [1]);
        var install = Path.Combine(sandbox.Root, "Apps", os == OsKind.MacOS ? "T-Rex.app" : "T-Rex");
        var result = Path.Combine(sandbox.Root, "update-result.json");
        var log = Path.Combine(sandbox.Root, "update.log");
        int exited;
        using (var done = System.Diagnostics.Process.Start(UpdateService.InstallerStartInfo(
            windows ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh", windows ? ["/c", "exit"] : ["-c", "exit 0"]))!)
        {
            done.WaitForExit();
            exited = done.Id;
        }
        var update = new DownloadedUpdate(package, Version, true) { Sha256 = new string('0', 64) };
        var (fileName, arguments) = UpdateService.InstallerCommand(os, script, update, install, exited, result, log, Path.Combine(sandbox.Root, "ready.json"));
        var start = UpdateService.InstallerStartInfo(fileName, arguments);
        foreach (var name in new[] { "HOME", "LOCALAPPDATA", "TREX_HOME", "AGEX_HOME" }) start.Environment[name] = Path.Combine(sandbox.Root, "profile", name);
        using var process = System.Diagnostics.Process.Start(start)!;
        Assert.True(process.WaitForExit(120_000), "The installer did not finish.");
        Assert.Equal(1, process.ExitCode);
        var recorded = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(result).TrimStart('\uFEFF'))!;
        Assert.False(recorded["ok"]!.GetValue<bool>());
        Assert.True(recorded["failed_step"]!.GetValue<string>() == "verify", recorded.ToJsonString());
        Assert.Contains("Checksum mismatch", recorded["message"]!.GetValue<string>());
        Assert.Equal(log, recorded["log_path"]!.GetValue<string>());
        Assert.False(Directory.Exists(install));
    }

    [Theory]
    [InlineData("[1,2,3]")]
    [InlineData("\"ok\"")]
    [InlineData("null")]
    [InlineData("{\"version\":\"9.9.9\"}")]
    public void A_result_that_is_not_the_installers_object_is_reported_instead_of_read_as_no_update(string json)
    {
        using var sandbox = new Sandbox("update-unreadable");
        var paths = sandbox.Platform.Paths;
        Directory.CreateDirectory(paths.Updates);
        File.WriteAllText(UpdateHandoff.ResultPath(paths), json);

        // Valid JSON that is not a result used to return null, which the caller shows as "no update happened".
        var outcome = UpdateHandoff.TakeOutcome(paths, Version);
        Assert.NotNull(outcome);
        Assert.False(outcome!.Ok);
        Assert.Equal("result", outcome.FailedStep);
        Assert.Contains("could not tell how the update ended", outcome.Message);

        var (title, text) = UpdateHandoff.Describe(outcome, Version, "https://example.test/releases");
        Assert.Equal("The last update could not be reported", title);
        Assert.Contains("https://example.test/releases", text);
        Assert.Contains(Version, text);

        // Nothing is removed before the user has been told; the acknowledgement is what removes it.
        Assert.True(File.Exists(UpdateHandoff.ResultPath(paths)));
        UpdateHandoff.Acknowledge(paths);
        Assert.Null(UpdateHandoff.TakeOutcome(paths, Version));
    }

    [Fact]
    public void A_failed_quiet_check_does_not_postpone_the_next_one()
    {
        var now = DateTimeOffset.UtcNow;
        var twoDaysAgo = now.AddDays(-2);
        Assert.True(UpdateCheckSchedule.IsDue(twoDaysAgo, now, enabled: true));
        // A first start has no recorded check at all, so it is due.
        Assert.True(UpdateCheckSchedule.IsDue(default, now, enabled: true));

        // The attempt fails: the earlier time stays, so the next start is due again instead of waiting a day.
        var afterFailure = UpdateCheckSchedule.AfterAttempt(twoDaysAgo, completed: false, now);
        Assert.Equal(twoDaysAgo, afterFailure);
        Assert.True(UpdateCheckSchedule.IsDue(afterFailure, now, enabled: true));

        // The attempt completes: the time moves and the next check waits a day.
        var afterSuccess = UpdateCheckSchedule.AfterAttempt(twoDaysAgo, completed: true, now);
        Assert.Equal(now, afterSuccess);
        Assert.False(UpdateCheckSchedule.IsDue(afterSuccess, now, enabled: true));
        Assert.True(UpdateCheckSchedule.IsDue(afterSuccess, afterSuccess.AddDays(1), enabled: true));

        // A user who turned checks off is never due.
        Assert.False(UpdateCheckSchedule.IsDue(default, now, enabled: false));
    }

    [Fact]
    public void A_success_result_reads_as_updated_and_a_kept_previous_folder_is_mentioned()
    {
        using var sandbox = new Sandbox("update-success");
        var paths = sandbox.Platform.Paths;
        Directory.CreateDirectory(paths.Updates);
        File.WriteAllText(UpdateHandoff.ResultPath(paths), "\uFEFF{\"ok\": true, \"version\": \"9.9.9\", \"failed_step\": null, \"message\": \"T-Rex 9.9.9 is installed.\", \"log_path\": \"x.log\", \"previous_dir\": \"C:/Apps/.trex-old-1\"}");
        var outcome = UpdateHandoff.TakeOutcome(paths, Version)!;
        var (title, text) = UpdateHandoff.Describe(outcome, Version, "https://example.test");
        Assert.Equal("Updated to T-Rex 9.9.9", title);
        Assert.Contains(".trex-old-1", text);
    }

    [Fact]
    public void An_installer_that_never_recorded_a_result_is_reported_from_its_pending_note()
    {
        using var sandbox = new Sandbox("update-pending");
        var paths = sandbox.Platform.Paths;
        UpdateHandoff.BeginRun(paths, Version, "1.0.0", UpdateHandoff.LogPath(paths, Version), true);
        var failed = UpdateHandoff.TakeOutcome(paths, "1.0.0")!;
        Assert.False(failed.Ok);
        Assert.Contains("stopped before it recorded a result", failed.Message);
        // Kept until the user has been told, then acknowledged.
        Assert.True(File.Exists(UpdateHandoff.PendingPath(paths)));
        UpdateHandoff.Acknowledge(paths);
        Assert.False(File.Exists(UpdateHandoff.PendingPath(paths)));

        UpdateHandoff.BeginRun(paths, Version, "1.0.0", UpdateHandoff.LogPath(paths, Version), true);
        Assert.True(UpdateHandoff.TakeOutcome(paths, Version)!.Ok);
    }

    [Fact]
    public void The_ready_file_names_this_process_and_version_for_the_installer_health_check()
    {
        using var sandbox = new Sandbox("update-ready");
        UpdateHandoff.WriteReady(sandbox.Platform.Paths, 1234, Version);
        var ready = JsonNode.Parse(File.ReadAllText(UpdateHandoff.ReadyPath(sandbox.Platform.Paths)))!;
        Assert.Equal(1234, ready["pid"]!.GetValue<int>());
        Assert.Equal(Version, ready["version"]!.GetValue<string>());
    }

    [Fact]
    public void Leftover_folders_with_an_install_record_are_removed_and_others_are_kept()
    {
        using var sandbox = new Sandbox("update-leftovers");
        var install = Directory.CreateDirectory(Path.Combine(sandbox.Root, "Programs", "T-Rex")).FullName;
        string Make(string name, string? product)
        {
            var folder = Directory.CreateDirectory(Path.Combine(sandbox.Root, "Programs", name)).FullName;
            if (product is not null) File.WriteAllText(Path.Combine(folder, "install.json"), "{\"product\": \"" + product + "\"}");
            return folder;
        }
        var old = Make(".trex-old-1", "T-Rex");
        var failed = Make(".trex-failed-2", "AGEX");
        var foreign = Make(".trex-old-3", "Other");
        var unmarked = Make(".trex-old-4", null);
        var unrelated = Make("notes", "T-Rex");
        Assert.Equal(2, UpdateHandoff.CleanLeftovers(install));
        Assert.False(Directory.Exists(old));
        Assert.False(Directory.Exists(failed));
        Assert.True(Directory.Exists(foreign));
        Assert.True(Directory.Exists(unmarked));
        Assert.True(Directory.Exists(unrelated));
    }

    [Fact]
    public void The_previous_version_the_mac_and_linux_installer_left_behind_is_removed_on_a_later_start()
    {
        using var sandbox = new Sandbox("update-shell-leftovers");
        var programs = Directory.CreateDirectory(Path.Combine(sandbox.Root, "Programs")).FullName;
        var install = Directory.CreateDirectory(Path.Combine(programs, "T-Rex")).FullName;
        // What install/trex-install.sh leaves when the previous version cannot be removed: the swap folder keeps it in "previous".
        var swap = Directory.CreateDirectory(Path.Combine(programs, ".trex-install.abc123")).FullName;
        var previous = Directory.CreateDirectory(Path.Combine(swap, "previous")).FullName;
        File.WriteAllText(Path.Combine(previous, "install.json"), "{\"product\": \"T-Rex\"}");
        // A swap folder that is still installing holds the new files, not a previous version: it must be left alone.
        var running = Directory.CreateDirectory(Path.Combine(programs, ".trex-install.live01")).FullName;
        var payload = Directory.CreateDirectory(Path.Combine(running, "payload")).FullName;
        File.WriteAllText(Path.Combine(payload, "install.json"), "{\"product\": \"T-Rex\"}");

        Assert.Equal(1, UpdateHandoff.CleanLeftovers(install));
        Assert.False(Directory.Exists(swap));
        Assert.True(Directory.Exists(running));
    }

    [Fact]
    public void A_folder_T_Rex_is_running_from_is_never_removed()
    {
        using var sandbox = new Sandbox("update-leftover-running");
        var programs = Directory.CreateDirectory(Path.Combine(sandbox.Root, "Programs")).FullName;
        var install = Directory.CreateDirectory(Path.Combine(programs, "T-Rex")).FullName;
        // A rollback that could not put the previous version back leaves the program running from the folder the updater marked for removal.
        var running = Directory.CreateDirectory(Path.Combine(programs, ".trex-old-9")).FullName;
        File.WriteAllText(Path.Combine(running, "install.json"), "{\"product\": \"T-Rex\"}");
        var idle = Directory.CreateDirectory(Path.Combine(programs, ".trex-old-10")).FullName;
        File.WriteAllText(Path.Combine(idle, "install.json"), "{\"product\": \"T-Rex\"}");

        Assert.Equal(1, UpdateHandoff.CleanLeftovers(install, running));
        Assert.True(Directory.Exists(running));
        Assert.False(Directory.Exists(idle));

        // The shell installer starts the previous version from "previous" inside its swap folder.
        var swap = Directory.CreateDirectory(Path.Combine(programs, ".trex-install.zz")).FullName;
        var previous = Directory.CreateDirectory(Path.Combine(swap, "previous")).FullName;
        File.WriteAllText(Path.Combine(previous, "install.json"), "{\"product\": \"T-Rex\"}");
        UpdateHandoff.CleanLeftovers(install, previous);
        Assert.True(Directory.Exists(swap), "the swap folder the running program sits in must be kept");
        Assert.True(File.Exists(Path.Combine(previous, "install.json")));
    }

    [Fact]
    public void An_AGEX_installation_of_the_compatibility_package_is_migrated_once_per_version()
    {
        using var sandbox = new Sandbox("update-legacy");
        var os = sandbox.Platform.Os;
        if (os == OsKind.MacOS) return;
        var folder = Directory.CreateDirectory(Path.Combine(sandbox.Root, "AGEX")).FullName;
        File.WriteAllText(Path.Combine(folder, "install.json"), "{\"product\": \"AGEX\", \"version\": \"" + TrexInfo.Version + "\"}");
        Assert.False(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));
        File.WriteAllBytes(Path.Combine(folder, os == OsKind.Windows ? "AgexDesktop.exe" : "AgexDesktop"), [0]);
        Assert.True(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));
        // A T-Rex install record (after the move) or an earlier attempt for this version stops it.
        Directory.CreateDirectory(sandbox.Platform.Paths.Updates);
        File.WriteAllText(UpdateHandoff.MigrationPath(sandbox.Platform.Paths), "{\"version\": \"" + TrexInfo.Version + "\"}");
        Assert.False(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));
        File.WriteAllText(UpdateHandoff.MigrationPath(sandbox.Platform.Paths), "{\"version\": \"0.0.1\"}");
        Assert.True(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));
        File.WriteAllText(Path.Combine(folder, "install.json"), "{\"product\": \"T-Rex\"}");
        Assert.False(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));
    }

    [Fact]
    public void Moving_an_AGEX_installation_runs_nothing_without_the_users_answer()
    {
        using var sandbox = new Sandbox("update-legacy-consent");
        var os = sandbox.Platform.Os;
        if (os == OsKind.MacOS) return;
        var folder = Directory.CreateDirectory(Path.Combine(sandbox.Root, "AGEX")).FullName;
        File.WriteAllText(Path.Combine(folder, "install.json"), "{\"product\": \"AGEX\", \"version\": \"" + TrexInfo.Version + "\"}");
        File.WriteAllBytes(Path.Combine(folder, os == OsKind.Windows ? "AgexDesktop.exe" : "AgexDesktop"), [0]);
        var installer = Path.Combine(folder, "install", os == OsKind.Windows ? "trex-install.ps1" : "trex-install.sh");
        Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
        File.WriteAllText(installer, "#!/bin/sh\nexit 0\n");
        Assert.True(UpdateService.NeedsLegacyMigration(os, folder, sandbox.Platform.Paths));

        var service = new UpdateService(sandbox.Platform, releaseUpdatesEnabled: false);
        // The script in that folder is not covered by a signature T-Rex can check, so it never starts on its own.
        var refused = Assert.Throws<InvalidOperationException>(() => service.StartLegacyMigration(folder, confirmed: false));
        Assert.Contains("cannot verify", refused.Message);
        Assert.False(File.Exists(UpdateHandoff.MigrationPath(sandbox.Platform.Paths)));
        Assert.False(File.Exists(UpdateHandoff.ResultPath(sandbox.Platform.Paths)));
    }
}
