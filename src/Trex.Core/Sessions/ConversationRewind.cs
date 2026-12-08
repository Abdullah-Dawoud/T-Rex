using Trex.Core.Projects;

namespace Trex.Core.Sessions;

/// <summary>What a rewind removed and what it kept, for the caller to show.</summary>
public sealed record RewindResult(bool Ok, IReadOnlyList<Session> Kept, IReadOnlyList<Session> Removed, bool FilesRestored, string Problem = "",
    IReadOnlyList<string>? FilesPutBack = null, IReadOnlyList<string>? FilesNotPutBack = null);

/// <summary>
/// Rolls a conversation back to a chosen message. This is a real backend rollback, not a view change:
/// later turns are deleted from the store, the context handed to the next agent is rebuilt from the turns that remain,
/// the provider's own native conversation (which still remembers the removed turns) is detached, and, in a git project,
/// files are restored to the snapshot taken before the first removed turn wrote anything.
/// </summary>
public sealed class ConversationRewind(SessionStore sessions, GitService git)
{
    /// <summary>
    /// Splits an ordered conversation. <paramref name="keepTarget"/> keeps the chosen turn (rewind to it);
    /// otherwise the chosen turn is removed too (undo from it, or edit it). Null when the turn is not in the conversation.
    /// </summary>
    public static (IReadOnlyList<Session> Kept, IReadOnlyList<Session> Removed)? Split(IReadOnlyList<Session> turns, string turnId, bool keepTarget)
    {
        var index = -1;
        for (var i = 0; i < turns.Count; i++) if (turns[i].Id == turnId) { index = i; break; }
        if (index < 0) return null;
        var cut = keepTarget ? index + 1 : index;
        return (turns.Take(cut).ToList(), turns.Skip(cut).ToList());
    }

    /// <summary>The earliest snapshot among the removed turns: the project as it was before any of them changed a file.</summary>
    public static string? EarliestSnapshot(IEnumerable<Session> removed) =>
        removed.OrderBy(turn => turn.CreatedAt).Select(turn => turn.SnapshotRef).FirstOrDefault(reference => reference.Length > 0);

    /// <summary>
    /// The project-relative paths the removed turns changed, including the old name of a renamed file: only these are put back by an undo.
    /// </summary>
    public static IReadOnlyList<string> ChangedPaths(IEnumerable<Session> removed) =>
        removed.SelectMany(turn => turn.Changes)
            .SelectMany(change => change.OldPath.Length > 0 ? new[] { change.OldPath, change.Path } : [change.Path])
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public async Task<RewindResult> RewindAsync(IReadOnlyList<Session> turns, string turnId, bool keepTarget, string? project, bool restoreFiles, CancellationToken cancellationToken = default)
    {
        if (Split(turns, turnId, keepTarget) is not { } split) return new(false, turns, [], false, "That message is no longer part of this conversation.");
        var (kept, removed) = split;
        if (removed.Count == 0) return new(true, kept, removed, false);
        var restored = false;
        IReadOnlyList<string> putBack = [];
        var paths = ChangedPaths(removed);
        if (restoreFiles && paths.Count > 0 && !string.IsNullOrEmpty(project) && EarliestSnapshot(removed) is { } snapshot)
        {
            GitRestoreReport report;
            try { report = await git.RestoreAsync(project, snapshot, paths, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Nothing is removed when the files cannot be put back: the turns stay, and the caller reports why.
                return new(false, turns, [], false, "Project files could not be checked or restored: " + ex.Message + " Nothing was removed.");
            }
            putBack = report.Restored;
            if (!report.Ok)
                // A path failed part way through: the tree is partly restored, so say exactly which paths came back and which did not, and keep the turns.
                return new(false, turns, [], false, report.Restored.Count + " of " + (report.Restored.Count + report.Failed.Count)
                    + " changed files were put back, so nothing was removed from this conversation. Could not restore: "
                    + string.Join("; ", report.Failed.Take(5)) + (report.Failed.Count > 5 ? "; and " + (report.Failed.Count - 5) + " more" : "") + ".",
                    report.Restored, report.Failed);
            restored = report.Restored.Count > 0;
        }
        foreach (var turn in removed) sessions.Delete(turn.Id);
        if (kept.Count > 0)
        {
            // The provider's own thread still contains the removed turns. The next turn rebuilds context from the turns that remain.
            var last = sessions.Load(kept[^1].Id) ?? kept[^1];
            foreach (var run in last.Runs) { run.NativeConversationId = null; run.NativeConversationModel = null; }
            sessions.Save(last);
            kept = kept.Take(kept.Count - 1).Append(last).ToList();
        }
        return new(true, kept, removed, restored, FilesPutBack: putBack);
    }
}
