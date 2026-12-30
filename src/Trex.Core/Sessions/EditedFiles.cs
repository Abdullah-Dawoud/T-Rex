using Trex.Core.Projects;

namespace Trex.Core.Sessions;

/// <summary>What going back to an earlier message did to the files, and the way to bring them back.</summary>
public sealed record EditedFiles(int Count, bool Left, Func<Task<bool>>? BringBack)
{
    public static readonly EditedFiles None = new(0, false, null);
}

/// <summary>
/// The files of the turns an edited message replaces. They go back to how they were before those turns, and what was there is kept, so
/// work the person did in the same files is never lost. Only files the turns themselves recorded are touched.
/// </summary>
public sealed class EditedFilesRewind(GitService git, string dataRoot)
{
    public async Task<EditedFiles> RunAsync(IReadOnlyList<Session> removed, CancellationToken cancellationToken = default)
    {
        var count = 0;
        var left = false;
        var back = new List<Func<Task<bool>>>();
        foreach (var turns in removed.Where(turn => turn.Project.Length > 0).GroupBy(turn => turn.Project, StringComparer.OrdinalIgnoreCase))
        {
            var changed = turns.SelectMany(turn => turn.Changes).Where(change => !change.Reverted).ToList();
            if (changed.Count == 0) continue;
            var paths = ConversationRewind.ChangedPaths(turns);
            try
            {
                if (ConversationRewind.EarliestSnapshot(turns) is { } before && await git.SnapshotAsync(turns.Key, // Named like a chat turn: it holds until T-Rex starts again, then the usual clean-up takes it away.
                    DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], cancellationToken).ConfigureAwait(false) is { } now)
                {
                    var report = await git.RestoreAsync(turns.Key, before, paths, cancellationToken).ConfigureAwait(false);
                    count += report.Restored.Count;
                    left |= !report.Ok;
                    if (report.Restored.Count > 0)
                    {
                        var restored = report.Restored.ToArray();
                        back.Add(async () => (await git.RestoreAsync(turns.Key, now, restored).ConfigureAwait(false)).Ok);
                    }
                }
                else if (ConversationWorkspace.IsOwned(dataRoot, turns.Key))
                {
                    // The chat's own folder keeps no history. What these turns made is set aside; a file they only changed stays as it is.
                    var made = changed.GroupBy(change => change.Path, StringComparer.OrdinalIgnoreCase).Where(group => group.Any(change => change.Kind == "added")).Select(group => group.Key);
                    var aside = Path.Combine(dataRoot, "backups", "edited", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
                    var moved = new List<(string From, string To)>();
                    foreach (var path in made)
                    {
                        var from = Path.GetFullPath(Path.Combine(turns.Key, path));
                        if (!ProjectScanner.IsInside(turns.Key, path) || !File.Exists(from)) continue;
                        var to = Path.GetFullPath(Path.Combine(aside, path));
                        try { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); moved.Add((from, to)); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left = true; }
                    }
                    left |= changed.Any(change => change.Kind != "added" && !moved.Any(item => item.From.Equals(Path.GetFullPath(Path.Combine(turns.Key, change.Path)), StringComparison.OrdinalIgnoreCase)));
                    count += moved.Count;
                    if (moved.Count > 0) back.Add(() => Task.FromResult(PutBack(moved)));
                }
                else left = true;
            }
            catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException) { left = true; }
        }
        if (count == 0 && !left) return EditedFiles.None;
        return new(count, left, back.Count == 0 ? null : async () =>
        {
            var ok = true;
            foreach (var step in back)
                try { ok &= await step().ConfigureAwait(false); }
                catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException) { ok = false; }
            return ok;
        });
    }

    /// <summary>A file the new run has made under the same name stays; the one set aside stays in its folder.</summary>
    private static bool PutBack(IReadOnlyList<(string From, string To)> moved)
    {
        var ok = true;
        foreach (var (from, to) in moved)
            try
            {
                if (File.Exists(from) || !File.Exists(to)) { ok = false; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                File.Move(to, from);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ok = false; }
        return ok;
    }
}
