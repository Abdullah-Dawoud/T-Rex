using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Projects;

/// <summary>
/// Git-aware safety: status, diffs, and snapshots that never touch the user's
/// working tree, index or branches. Snapshots are commits under
/// <c>refs/trex/snapshots/</c>, built with a temporary index file.
/// </summary>
public sealed class GitService(IPlatformService platform, ProcessRunner runner)
{
    private const string SnapshotRefs = "refs/trex/snapshots/";

    public string? GitPath => platform.FindExecutable("git");

    /// <summary>The name a snapshot was taken under (the session it belongs to), or empty when T-Rex did not make the reference.</summary>
    internal static string SnapshotName(string reference) =>
        new[] { SnapshotRefs, EarlierNames.SnapshotRefs }.FirstOrDefault(prefix => reference.StartsWith(prefix, StringComparison.Ordinal)) is { } made ? reference[made.Length..] : "";

    public bool IsRepository(string project) =>
        GitPath is not null && (Directory.Exists(Path.Combine(project, ".git")) || File.Exists(Path.Combine(project, ".git")));

    private async Task<ProcessResult> GitAsync(string project, IEnumerable<string> arguments, IDictionary<string, string?>? extraEnvironment = null,
        CancellationToken cancellationToken = default, IReadOnlyList<string>? configuration = null)
    {
        // Every command here is local (no fetch or push), so Git needs no credential helper, SSH agent, proxy or the user's GIT_* variables:
        // it gets the allowlisted environment (system and profile locations, no tokens). The profile folders keep the user's global settings
        // such as core.autocrlf and safe.directory.
        var environment = ChildEnvironments.Default(platform);
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GIT_OPTIONAL_LOCKS"] = "0";
        if (extraEnvironment is not null) foreach (var (key, value) in extraEnvironment) environment[key] = value;
        return await runner.RunAsync(new ProcessRequest
        {
            FileName = GitPath ?? throw new InvalidOperationException("Git is not installed."),
            Arguments = ["-C", project, .. configuration ?? [], .. arguments],
            WorkingDirectory = project, Environment = environment, Timeout = TimeSpan.FromSeconds(60), Label = "git",
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A hooks folder that is never created, so Git finds no hook (reference-transaction, post-index-change and the rest).</summary>
    private static readonly string NoHooks = Path.Combine(Path.GetTempPath(), "trex-no-git-hooks-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Command-line settings that stop repository, user and system Git configuration from running code during T-Rex's own Git calls: no fsmonitor
    /// hook, no hooks at all, no signing program, no automatic maintenance, and every filter driver the configuration names reduced to no command.
    /// Command-line settings outrank every configuration file and reach Git's own child processes. Attributes still apply (line endings, text and
    /// binary), so only the configured programs are skipped. Null when a configured filter cannot be switched off this way; the caller then skips
    /// the Git call rather than run it.
    /// </summary>
    internal async Task<IReadOnlyList<string>?> NeutralConfigurationAsync(string project, CancellationToken cancellationToken)
    {
        var settings = new List<string>
        {
            "-c", "core.fsmonitor=false", "-c", "core.hooksPath=" + NoHooks, "-c", "commit.gpgSign=false",
            "-c", "gc.auto=0", "-c", "maintenance.auto=false",
        };
        // Reading the configuration runs nothing. Each driver's clean, smudge and process commands become empty, and a required driver is no
        // longer required, so Git stores and writes the file content as it is.
        var drivers = await GitAsync(project, ["config", "--null", "--name-only", "--get-regexp", @"^filter\..+\.(clean|smudge|process)$"],
            cancellationToken: cancellationToken, configuration: settings).ConfigureAwait(false);
        if (!drivers.Succeeded) return drivers.ExitCode == 1 ? settings : null; // 1: no such setting
        // Names are separated by NUL; the output reader ends the last one with a line break.
        var keys = drivers.Stdout.TrimEnd('\r', '\n').Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var dot = key.LastIndexOf('.');
            // A name that cannot be written back as one -c setting (a line break or '=' in it) would stay active: refuse instead.
            if (!key.StartsWith("filter.", StringComparison.Ordinal) || dot <= "filter.".Length || key.IndexOfAny(['\r', '\n', '=']) >= 0) return null;
            names.Add(key["filter.".Length..dot]);
        }
        foreach (var name in names)
            settings.AddRange(["-c", $"filter.{name}.clean=", "-c", $"filter.{name}.smudge=", "-c", $"filter.{name}.process=", "-c", $"filter.{name}.required=false"]);
        return settings;
    }

    public async Task<IReadOnlyList<string>> StatusAsync(string project, CancellationToken cancellationToken = default)
    {
        if (!IsRepository(project)) return [];
        // Runs when a request is prepared with Read files on, whatever Run commands says, so it runs no configured program. Submodules are compared
        // by commit only: their own status would read their own configuration.
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral) return [];
        var result = await GitAsync(project, ["status", "--porcelain=v1", "--untracked-files=all", "--ignore-submodules=dirty"], cancellationToken: cancellationToken,
            configuration: neutral).ConfigureAwait(false);
        return result.Succeeded ? result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(500).ToList() : [];
    }

    public async Task<string> DiffAsync(string project, string relativePath, string? baseRef = null, CancellationToken cancellationToken = default)
    {
        if (!IsRepository(project) || !ProjectScanner.IsInside(project, relativePath)) return "";
        // Viewing a diff runs no configured program: no external diff driver, no text conversion helper, no filter, no hook.
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral) return "";
        var args = new List<string> { "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--ignore-submodules=dirty" };
        if (baseRef is not null) args.Add(baseRef);
        args.AddRange(["--", relativePath]);
        var result = await GitAsync(project, args, cancellationToken: cancellationToken, configuration: neutral).ConfigureAwait(false);
        var text = result.Stdout;
        if (text.Length == 0 && baseRef is null)
        {
            // Untracked file: show it as an addition.
            var full = Path.Combine(project, relativePath);
            if (File.Exists(full) && new FileInfo(full).Length < 256 * 1024)
                text = "new file\n" + string.Join('\n', File.ReadLines(full).Take(400).Select(line => "+" + line));
        }
        return text.Length > 200_000 ? text[..200_000] + "\n... (diff shortened)" : text;
    }

    /// <summary>
    /// Records every file (tracked and untracked, respecting .gitignore) in a
    /// commit object under refs/trex/snapshots/&lt;name&gt;. The working tree,
    /// the index and HEAD are unchanged.
    /// </summary>
    public async Task<string?> SnapshotAsync(string project, string name, CancellationToken cancellationToken = default)
    {
        if (!IsRepository(project)) return null;
        // Taken automatically before agent work, so it runs no configured program: no clean or process filter, no hook (post-index-change,
        // reference-transaction), no signing program. Files are recorded as they are on disk.
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral) return null;
        var tempIndex = Path.Combine(platform.Paths.Temp.EnsureTempDirectory(), $"trex-index-{Guid.NewGuid():N}");
        try
        {
            var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = tempIndex };
            Task<ProcessResult> Git(IEnumerable<string> arguments, IDictionary<string, string?>? environment = null) =>
                GitAsync(project, arguments, environment, cancellationToken, neutral);
            var head = await Git(["rev-parse", "--verify", "-q", "HEAD"]).ConfigureAwait(false);
            if (head.Succeeded) await Git(["read-tree", "HEAD"], env).ConfigureAwait(false);
            var add = await Git(["add", "-A", "--", "."], env).ConfigureAwait(false);
            if (!add.Succeeded) return null;
            var tree = await Git(["write-tree"], env).ConfigureAwait(false);
            if (!tree.Succeeded) return null;
            var commitArgs = new List<string> { "-c", "user.name=Trex", "-c", "user.email=trex@localhost", "commit-tree", tree.Stdout.Trim(), "-m", $"T-Rex snapshot before {name}" };
            if (head.Succeeded) commitArgs.AddRange(["-p", head.Stdout.Trim()]);
            var commit = await Git(commitArgs).ConfigureAwait(false);
            if (!commit.Succeeded) return null;
            var reference = SnapshotRefs + name;
            var update = await Git(["update-ref", reference, commit.Stdout.Trim()]).ConfigureAwait(false);
            return update.Succeeded ? reference : null;
        }
        finally
        {
            try { File.Delete(tempIndex); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Files that differ between a snapshot and the working tree. A check that cannot run throws <see cref="GitChangeCheckException"/>:
    /// an empty list means the two are identical, so a failure must never look like "nothing changed".
    /// </summary>
    public async Task<IReadOnlyList<string>> ChangedSinceAsync(string project, string snapshotRef, CancellationToken cancellationToken = default) =>
        await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is { } neutral
            ? await ChangedSinceAsync(project, snapshotRef, neutral, cancellationToken).ConfigureAwait(false)
            : throw new GitChangeCheckException("Git is not available or its configuration cannot be neutralized, so the change check did not run.");

    /// <summary>The comparison runs no configured program, like the snapshot it compares with.</summary>
    private async Task<IReadOnlyList<string>> ChangedSinceAsync(string project, string snapshotRef, IReadOnlyList<string> neutral, CancellationToken cancellationToken)
    {
        var tempIndex = Path.Combine(platform.Paths.Temp.EnsureTempDirectory(), $"trex-index-{Guid.NewGuid():N}");
        try
        {
            var env = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = tempIndex };
            var read = await GitAsync(project, ["read-tree", snapshotRef], env, cancellationToken, neutral).ConfigureAwait(false);
            if (!read.Succeeded) throw new GitChangeCheckException(Reason("The snapshot could not be read", read));
            var add = await GitAsync(project, ["add", "-A", "--", "."], env, cancellationToken, neutral).ConfigureAwait(false);
            if (!add.Succeeded) throw new GitChangeCheckException(Reason("The working tree could not be staged for comparison", add));
            var diff = await GitAsync(project, ["diff", "--cached", "--name-status", "--no-ext-diff", "--no-textconv", snapshotRef], env, cancellationToken, neutral).ConfigureAwait(false);
            if (!diff.Succeeded) throw new GitChangeCheckException(Reason("The comparison could not be read", diff));
            return diff.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        finally
        {
            try { File.Delete(tempIndex); } catch (IOException) { }
        }
    }

    private static string Reason(string what, ProcessResult result) =>
        what + " (git exited with code " + (result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none")
        + (string.IsNullOrWhiteSpace(result.Stderr) ? ")." : ": " + result.Stderr.Trim() + ").");

    /// <summary>
    /// Every snapshot reference in the repository, for the startup sweep. Empty when the list cannot be read, so a sweep that cannot see the
    /// references removes none of them. Runs no configured program, like the snapshots it lists.
    /// </summary>
    public async Task<IReadOnlyList<string>> SnapshotRefsAsync(string project, CancellationToken cancellationToken = default)
    {
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral) return [];
        var list = await GitAsync(project, ["for-each-ref", "--format=%(refname)", SnapshotRefs, EarlierNames.SnapshotRefs],
            cancellationToken: cancellationToken, configuration: neutral).ConfigureAwait(false);
        return list.Succeeded
            ? list.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length > 0).ToList()
            : [];
    }

    /// <summary>
    /// Removes a snapshot reference whose session no longer needs it. This never takes work with it: the snapshot commit's parent is HEAD, so
    /// no commit the user made depends on it, and its tree is a copy of files that are still on disk. Only the snapshot's own objects become
    /// unreachable, and Git prunes those later. Only a reference T-Rex made is removed.
    /// </summary>
    public async Task<bool> DeleteSnapshotAsync(string project, string snapshotRef, CancellationToken cancellationToken = default)
    {
        if (SnapshotName(snapshotRef).Length == 0) return false;
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral) return false;
        var delete = await GitAsync(project, ["update-ref", "-d", snapshotRef], cancellationToken: cancellationToken, configuration: neutral).ConfigureAwait(false);
        return delete.Succeeded;
    }

    /// <summary>
    /// Puts the given project-relative paths back to their snapshot content and removes the ones the snapshot did not have.
    /// A null set means every path that differs. Paths outside the set are never touched, so the user's own edits to other files survive
    /// an undo of agent work. Every path is attempted and the report names the ones that failed: a half-restored tree is never reported
    /// as success. Callers must confirm with the user first.
    /// </summary>
    public async Task<GitRestoreReport> RestoreAsync(string project, string snapshotRef, IReadOnlyCollection<string>? paths = null, CancellationToken cancellationToken = default)
    {
        if (SnapshotName(snapshotRef).Length == 0)
            throw new GitChangeCheckException("That is not a snapshot T-Rex made, so nothing was restored.");
        if (paths is { Count: 0 }) return GitRestoreReport.Empty;
        // Finding what changed runs no configured program. Writing the files back is the user's confirmed undo and keeps the repository's
        // smudge filters, so a snapshot taken by an earlier version (stored through its clean filters) still restores correctly.
        if (await NeutralConfigurationAsync(project, cancellationToken).ConfigureAwait(false) is not { } neutral)
            throw new GitChangeCheckException("Git is not available or its configuration cannot be neutralized, so nothing was restored.");
        var changed = await ChangedSinceAsync(project, snapshotRef, neutral, cancellationToken).ConfigureAwait(false);
        var wanted = paths?.Select(NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var restored = new List<string>();
        var failed = new List<string>();
        foreach (var line in changed)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2) continue;
            var status = parts[0];
            var path = parts[^1];
            // A rename or a copy reports both names, and the turn recorded whichever of them it knew about.
            var old = parts.Length >= 3 ? parts[1] : "";
            if (!ProjectScanner.IsInside(project, path)) continue;
            if (wanted is not null && !new[] { path, old }.Any(name => name.Length > 0 && wanted.Contains(NormalizePath(name)))) continue;
            try
            {
                if (status.StartsWith('R') && old.Length > 0)
                {
                    // Renamed after the snapshot: the new name goes, and the old one comes back under its own name with its snapshot content.
                    DeleteUnder(project, path);
                    await PutBackAsync(project, snapshotRef, old, cancellationToken).ConfigureAwait(false);
                    restored.Add(old);
                }
                else if (status.StartsWith('A') || status.StartsWith('C'))
                {
                    // Added or copied after the snapshot: it did not exist there, so it is removed.
                    DeleteUnder(project, path);
                    restored.Add(path);
                }
                else
                {
                    await PutBackAsync(project, snapshotRef, path, cancellationToken).ConfigureAwait(false);
                    restored.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or GitChangeCheckException)
            {
                // One path failing must not abandon the rest: the caller reports both lists and removes nothing.
                failed.Add(path + " (" + ex.Message + ")");
            }
        }
        return new(restored, failed);
    }

    private static void DeleteUnder(string project, string path)
    {
        var full = Path.Combine(project, path);
        if (File.Exists(full)) File.Delete(full);
        else if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
    }

    private async Task PutBackAsync(string project, string snapshotRef, string path, CancellationToken cancellationToken)
    {
        // A restore has to hand back the bytes that were there. The user's global git config is inherited on purpose, and with
        // core.autocrlf=true - the common Windows default - git restore rewrites a file committed with LF as CRLF, so undoing a turn
        // would change a file it was only supposed to put back. Measured on a scratch repo: LF in, CRLF out, six bytes become seven.
        var restore = await GitAsync(project, ["restore", "--source", snapshotRef, "--worktree", "--", path],
            configuration: ["-c", "core.autocrlf=false"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!restore.Succeeded) throw new IOException(Reason("That file could not be put back", restore));
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.Replace('\\', '/');
        while (trimmed.StartsWith("./", StringComparison.Ordinal)) trimmed = trimmed[2..];
        return trimmed.TrimStart('/');
    }
}

/// <summary>What a restore put back and what it could not, per path. Only a clean report lets the caller remove the turns that asked for it.</summary>
public sealed record GitRestoreReport(IReadOnlyList<string> Restored, IReadOnlyList<string> Failed)
{
    public static GitRestoreReport Empty { get; } = new([], []);
    public bool Ok => Failed.Count == 0;
}

public sealed class GitChangeCheckException(string message) : Exception(message);

internal static class TempDirectoryExtensions
{    public static string EnsureTempDirectory(this string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
