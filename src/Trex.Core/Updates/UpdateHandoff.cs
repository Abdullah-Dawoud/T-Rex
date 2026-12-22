using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Updates;

/// <summary>What the installer recorded about one update run (update-result.json).</summary>
public sealed record UpdateOutcome(bool Ok, string Version, string? FailedStep, string Message, string? LogPath, string? PreviousDir);

/// <summary>A started installer: the script that runs, where it records its outcome, and its log.</summary>
public sealed record UpdateLaunch(string ScriptPath, bool ScriptFromRelease, string ResultPath, string LogPath, string ReadyPath);

/// <summary>
/// Files the app and the installer share for one update, all in the profile's update folder and none holding a secret:
/// <list type="bullet">
/// <item>update-pending.json, written by the app when it starts the installer, so an installer that never finished is reported too;</item>
/// <item>update-result.json, written by the installer when it finishes (ok, version, failed_step, message, log_path, previous_dir);</item>
/// <item>ready.json, written by the app once its window is open. The installer waits for it (with this process id) before it removes the
/// previous version: that is the health check.</item>
/// </list>
/// </summary>
public static class UpdateHandoff
{
    public const string ResultFileName = "update-result.json";
    public const string PendingFileName = "update-pending.json";
    public const string ReadyFileName = "ready.json";
    public const string MigrationFileName = "legacy-migration.json";

    public static string ResultPath(AppPaths paths) => Path.Combine(paths.Updates, ResultFileName);
    public static string PendingPath(AppPaths paths) => Path.Combine(paths.Updates, PendingFileName);
    public static string ReadyPath(AppPaths paths) => Path.Combine(paths.Updates, ReadyFileName);
    public static string MigrationPath(AppPaths paths) => Path.Combine(paths.Updates, MigrationFileName);
    public static string LogPath(AppPaths paths, string version) => Path.Combine(paths.LogsRoot, $"update-{version}.log");

    /// <summary>Clears the files of an earlier run and records that an installer for <paramref name="version"/> is starting.</summary>
    public static void BeginRun(AppPaths paths, string version, string previousVersion, string logPath, bool scriptFromRelease)
    {
        Directory.CreateDirectory(paths.Updates);
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        foreach (var stale in new[] { ResultPath(paths), ReadyPath(paths) }) TryDelete(stale);
        Write(PendingPath(paths), new JsonObject
        {
            ["version"] = version, ["previous_version"] = previousVersion, ["log_path"] = logPath,
            ["script_from_release"] = scriptFromRelease, ["started_at"] = DateTimeOffset.UtcNow.ToString("o"),
        });
    }

    /// <summary>Writes the ready file for the installer's health check. Called once the main window is open.</summary>
    public static void WriteReady(AppPaths paths, int processId, string version, TrexLog? log = null)
    {
        try
        {
            Directory.CreateDirectory(paths.Updates);
            Write(ReadyPath(paths), new JsonObject { ["pid"] = processId, ["version"] = version, ["at"] = DateTimeOffset.UtcNow.ToString("o") });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("update_ready_write_failed", ex); }
    }

    /// <summary>True while an installer started by this profile has not recorded its result yet.</summary>
    public static bool IsRunPending(AppPaths paths) => File.Exists(PendingPath(paths)) && !File.Exists(ResultPath(paths));

    /// <summary>
    /// Reads the outcome of the last update and leaves the files in place: the caller calls <see cref="Acknowledge"/> once the user has been
    /// told, so a result is never removed before it is shown. Without a result file, a pending note means the installer stopped before it
    /// recorded one: running the version it installed counts as success, anything else as a failure. Returns null only when there was no update
    /// at all; a result that cannot be understood is a failure with its reason, never a silent "nothing happened".
    /// </summary>
    public static UpdateOutcome? TakeOutcome(AppPaths paths, string currentVersion, TrexLog? log = null)
    {
        var resultPath = ResultPath(paths);
        var pendingPath = PendingPath(paths);
        try
        {
            if (File.Exists(resultPath))
            {
                var outcome = ReadResult(File.ReadAllText(resultPath));
                if (outcome is not null) log?.Write("update_outcome", new { ok = outcome.Ok, version = outcome.Version, step = outcome.FailedStep });
                return outcome;
            }
            if (!File.Exists(pendingPath)) return null;
            var pending = JsonNode.Parse(File.ReadAllText(pendingPath)) as JsonObject;
            var version = Text(pending?["version"]) ?? "";
            var logPath = Text(pending?["log_path"]);
            log?.Write("update_outcome_missing", new { version, current = currentVersion });
            return version.Length > 0 && TrexInfo.CompareVersions(version, currentVersion) == 0
                ? new UpdateOutcome(true, version, null, $"T-Rex {version} is installed.", logPath, null)
                : new UpdateOutcome(false, version, "unknown", "The installer stopped before it recorded a result.", logPath, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Error("update_outcome_read_failed", ex);
            // The file stays: the user is told what happened before anything is removed, and a later start can still report it.
            return Unreadable("the result file could not be read (" + ex.GetType().Name + ")");
        }
    }

    /// <summary>Removes the result and pending note of the last update, once the user has been told how it ended.</summary>
    public static void Acknowledge(AppPaths paths)
    {
        TryDelete(ResultPath(paths));
        TryDelete(PendingPath(paths));
    }

    /// <summary>
    /// Deletes downloaded packages of versions that are already installed or older (each is about 300 MB). A newer download, waiting to be
    /// installed, and every folder that isn't named like a version stay.
    /// </summary>
    public static void CleanDownloads(AppPaths paths, string currentVersion, TrexLog? log = null)
    {
        if (!Directory.Exists(paths.Updates) || IsRunPending(paths)) return;
        foreach (var folder in Directory.GetDirectories(paths.Updates))
        {
            if (!Version.TryParse(Path.GetFileName(folder), out _) || TrexInfo.CompareVersions(Path.GetFileName(folder), currentVersion) > 0) continue;
            try { Directory.Delete(folder, recursive: true); log?.Write("update_download_removed", new { version = Path.GetFileName(folder) }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("update_download_remove_failed", ex); }
        }
    }

    /// <summary>Waits while an installer is still running (it writes its result after the new version reports ready), then takes the outcome.</summary>
    public static async Task<UpdateOutcome?> WaitForOutcomeAsync(AppPaths paths, string currentVersion, TimeSpan timeout, TrexLog? log, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (IsRunPending(paths) && DateTime.UtcNow < deadline) await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        return TakeOutcome(paths, currentVersion, log);
    }

    public static UpdateOutcome? ReadResult(string json)
    {
        // Valid JSON that is not the object the installer writes (an array, a string, null) used to read as "no update", so an update that ran
        // and failed was never mentioned. Every shape that is not a result is now a failure that says the outcome is unknown.
        if (JsonNode.Parse(json.TrimStart('﻿')) is not JsonObject root)
            return Unreadable("the result file is valid JSON but not an object");
        if (root["ok"] is not JsonValue value || !value.TryGetValue<bool>(out var flag))
            return Unreadable("the result file has no ok field");
        return new UpdateOutcome(flag, Text(root["version"]) ?? "", Text(root["failed_step"]), Text(root["message"]) ?? "", Text(root["log_path"]), Text(root["previous_dir"]));
    }

    /// <summary>A result T-Rex cannot understand: reported as a failure that names what was wrong, never as "no update".</summary>
    private static UpdateOutcome Unreadable(string reason) => new(false, "", "result", $"T-Rex could not tell how the update ended: {reason}.", null, null);

    /// <summary>Plain words for the installer's step names.</summary>
    public static string StepLabel(string? step) => step switch
    {
        "check-system" => "checking this computer",
        "close-app" => "closing T-Rex",
        "download" => "downloading the package",
        "verify" => "verifying the package",
        "extract" => "unpacking the package",
        "close-processes" => "closing other T-Rex programs",
        "swap" => "replacing the program files",
        "check-new-version" => "checking the new version",
        "path" => "updating the PATH",
        "shortcut" => "creating the Start Menu shortcut",
        "launch" => "starting the new version",
        "health-check" => "waiting for the new version to open",
        "cleanup" => "removing the previous version",
        "unknown" or null or "" => "an unknown step",
        _ => step,
    };

    /// <summary>The title and text shown for an outcome: what happened, which step failed, what to do, and where the log is.</summary>
    public static (string Title, string Text) Describe(UpdateOutcome outcome, string currentVersion, string manualDownloadUrl)
    {
        var version = outcome.Version.Length > 0 ? outcome.Version : "the new version";
        if (outcome.Ok)
        {
            var kept = outcome.PreviousDir is { Length: > 0 } dir ? $" The previous version could not be removed yet; T-Rex removes {dir} on a later start." : "";
            return ($"Updated to T-Rex {version}", $"T-Rex {version} is installed and running.{kept}");
        }
        if (outcome.FailedStep == "result")
            return ("The last update could not be reported",
                $"{outcome.Message} You are running T-Rex {currentVersion}. "
                + $"Open Settings > Updates to check for the new version, or download it by hand: {manualDownloadUrl}");
        var text = new StringBuilder();
        text.Append($"The update stopped while {StepLabel(outcome.FailedStep)}. ");
        if (outcome.Message.Length > 0) text.Append(outcome.Message.TrimEnd('.')).Append(". ");
        text.Append($"You are using T-Rex {currentVersion}; nothing was lost. ");
        text.Append($"Try again from Settings > Updates, or download T-Rex {version} by hand: {manualDownloadUrl}");
        if (outcome.LogPath is { Length: > 0 } logPath) text.Append($"\nLog: {logPath}");
        return ($"The update to T-Rex {version} did not finish", text.ToString());
    }

    /// <summary>
    /// Removes folders an earlier install left next to <paramref name="installFolder"/>: the Windows updater's ".trex-old-*",
    /// ".trex-failed-*" and ".trex-new-*", and the macOS and Linux installer's ".trex-install.*" swap folder, which holds the previous
    /// version in "previous/" when it could not be removed. Only folders that carry a T-Rex or AGEX install record are touched. Never throws;
    /// returns how many were removed.
    /// </summary>
    public static int CleanLeftovers(string installFolder, TrexLog? log = null) =>
        CleanLeftovers(installFolder, AppContext.BaseDirectory, log);

    /// <summary>
    /// Same, with the folder the running program sits in given explicitly. A rollback that could not put the previous version back leaves
    /// T-Rex running from the very folder an earlier attempt marked for removal, and a running program cannot delete itself on Windows.
    /// </summary>
    internal static int CleanLeftovers(string installFolder, string? runningFolder, TrexLog? log = null)
    {
        var removed = 0;
        var running = runningFolder is { Length: > 0 }
            ? Path.GetFullPath(runningFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : null;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(installFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent is null || !Directory.Exists(parent)) return 0;
            foreach (var folder in Directory.EnumerateDirectories(parent, ".trex-*"))
            {
                var name = Path.GetFileName(folder);
                if (!IsLeftover(name)) continue;
                if (running is not null && (string.Equals(folder, running, comparison) || running.StartsWith(folder + Path.DirectorySeparatorChar, comparison)))
                {
                    log?.Write("update_leftover_in_use", new { folder = name });
                    continue;
                }
                if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint) || !IsOwnedLeftover(folder)) continue;
                try { Directory.Delete(folder, recursive: true); removed++; log?.Write("update_leftover_removed", new { folder = name }); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Write("update_leftover_kept", new { folder = name, error = ex.GetType().Name }); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("update_leftover_scan_failed", ex); }
        return removed;
    }

    /// <summary>True for the folder names an installer leaves behind when it keeps the version it replaced.</summary>
    private static bool IsLeftover(string name) =>
        name.StartsWith(".trex-old-", StringComparison.Ordinal) || name.StartsWith(".trex-failed-", StringComparison.Ordinal)
        || name.StartsWith(".trex-new-", StringComparison.Ordinal) || name.StartsWith(".trex-install.", StringComparison.Ordinal);

    /// <summary>
    /// True when a leftover holds a T-Rex install record: directly (the Windows updater's folders) or in "previous", which is where the macOS
    /// and Linux installer puts the version it replaced. A swap folder that is still installing has neither.
    /// </summary>
    private static bool IsOwnedLeftover(string folder) =>
        IsOwnedFolder(folder) || IsOwnedFolder(Path.Combine(folder, "previous"));

    /// <summary>True when the folder holds an install.json written by the T-Rex or AGEX installer.</summary>
    public static bool IsOwnedFolder(string folder) => ProductOf(Path.Combine(folder, InstallMarker.FileName)) is { } product &&
        (product == TrexInfo.DisplayName || TrexInfo.LegacyNames.Products.Contains(product, StringComparer.Ordinal));

    /// <summary>The "product" of an install record, or null.</summary>
    public static string? ProductOf(string markerPath)
    {
        try
        {
            if (!File.Exists(markerPath) || new FileInfo(markerPath).Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return JsonNode.Parse(File.ReadAllText(markerPath).TrimStart('﻿')) is JsonObject marker ? Text(marker["product"]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static void Write(string path, JsonObject value)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, value.ToJsonString(Json.Options), new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
