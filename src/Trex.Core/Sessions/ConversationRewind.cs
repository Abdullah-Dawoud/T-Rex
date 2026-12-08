using Trex.Core.Projects;

namespace Trex.Core.Sessions;

/// <summary>
/// What a rewind removed and what it kept, for the caller to show. <paramref name="FilesBlocked"/> marks the one refusal the person can
/// overrule: the messages could be removed, but the project files could not be put back, so nothing was removed. The caller offers the
/// same undo without the files instead of deciding for them.
/// </summary>
public sealed record RewindResult(bool Ok, IReadOnlyList<Session> Kept, IReadOnlyList<Session> Removed, bool FilesRestored, string Problem = "",
    IReadOnlyList<string>? FilesPutBack = null, IReadOnlyList<string>? FilesNotPutBack = null, bool FilesBlocked = false);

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
    /// The project-relative paths the removed turns changed, including the old name of a renamed file: only these are put back,
    /// so the user's own edits to files these turns never touched survive the undo.
    /// </summary>
    public static IReadOnlyList<string> ChangedPaths(IEnumerable<Session> removed) =>
        removed.SelectMany(turn => turn.Changes)
            .SelectMany(change => change.OldPath.Length > 0 ? new[] { change.OldPath, change.Path } : [change.Path])
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The removed turns grouped by the project each one ran in. A turn that recorded no project uses the one the caller passed,
    /// which is the project on screen now.
    /// </summary>
    private static IEnumerable<(string Project, List<Session> Turns)> ByProject(IEnumerable<Session> removed, string? project) =>
        removed.GroupBy(turn => turn.Project.Length > 0 ? turn.Project : project ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, group.ToList()));

    /// <summary>
    /// Marks the rows an undo put back, so the changes surface reads them as reverted rather than changed. The turn's record stays: this only
    /// says the file is no longer different. Returns how many rows were marked.
    /// </summary>
    public static int MarkReverted(Session session, IEnumerable<string> putBack)
    {
        var paths = putBack.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0) return 0;
        var marked = 0;
        foreach (var change in session.Changes)
        {
            if (!paths.Contains(change.Path) && !(change.OldPath.Length > 0 && paths.Contains(change.OldPath))) continue;
            change.Reverted = true;
            marked++;
        }
        return marked;
    }

    public async Task<RewindResult> RewindAsync(IReadOnlyList<Session> turns, string turnId, bool keepTarget, string? project, bool restoreFiles, CancellationToken cancellationToken = default)
    {
        if (Split(turns, turnId, keepTarget) is not { } split) return new(false, turns, [], false, "That message is no longer part of this conversation.");
        var (kept, removed) = split;
        if (removed.Count == 0) return new(true, kept, removed, false);
        var restored = false;
        IReadOnlyList<string> putBack = [];
        if (restoreFiles)
        {
            // Every turn recorded the project it ran in, and a snapshot only exists inside the repository that took it, so a conversation
            // that moved between projects is put back project by project, each from its own snapshot.
            foreach (var (groupProject, groupTurns) in ByProject(removed, project))
            {
                var paths = ChangedPaths(groupTurns);
                if (paths.Count == 0)
                {
                    // Nothing was recorded for these turns. Undo is only safe when there is nothing in the project left to put back:
                    // a difference now could be the user's own work, and T-Rex cannot tell it apart from the agent's.
                    if (groupProject.Length == 0 || EarliestSnapshot(groupTurns) is not { } recorded) continue;
                    try
                    {
                        if ((await git.ChangedSinceAsync(groupProject, recorded, cancellationToken).ConfigureAwait(false)).Count > 0)
                            return new(false, turns, [], false, "These turns did not record which files they changed, so T-Rex cannot tell their edits from your own. "
                                + "Nothing was removed.", FilesBlocked: true);
                    }
                    catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        return new(false, turns, [], false, "Project files could not be checked: " + ex.Message + " Nothing was removed.", FilesBlocked: true);
                    }
                    continue;
                }
                if (groupProject.Length == 0 || EarliestSnapshot(groupTurns) is not { } snapshot)
                {
                    // No snapshot to go back to (a project without Git, or one saved before snapshots existed): the files stay as the agent left
                    // them, so the turns that changed them stay too. Removing them would claim a rollback that did not happen.
                    return new(false, turns, [], false, "These turns changed " + paths.Count + " file" + (paths.Count == 1 ? "" : "s")
                        + ", but there is no saved snapshot to put back, so nothing was removed. Undo restores files only in a project with Git.",
                        FilesBlocked: true);
                }
                GitRestoreReport report;
                try { report = await git.RestoreAsync(groupProject, snapshot, paths, cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // Nothing is removed when the files cannot be put back: the turns stay, and the caller offers the undo without them.
                    return new(false, turns, [], false, "Project files could not be checked or restored: " + ex.Message + " Nothing was removed.",
                        FilesBlocked: true);
                }
                if (!report.Ok)
                    // A path failed part way through: the tree is partly restored, so say exactly which paths came back and which did not, and keep the turns.
                    return new(false, turns, [], false, report.Restored.Count + " of " + (report.Restored.Count + report.Failed.Count)
                        + " changed files were put back, so nothing was removed from this conversation. Could not restore: "
                        + string.Join("; ", report.Failed.Take(5)) + (report.Failed.Count > 5 ? "; and " + (report.Failed.Count - 5) + " more" : "") + ".",
                        report.Restored, report.Failed, FilesBlocked: true);
                putBack = [.. putBack, .. report.Restored];
                restored |= report.Restored.Count > 0;
            }
        }
        foreach (var turn in removed)
        {
            sessions.Delete(turn.Id);
            // The snapshot existed so this turn could be undone, and the turn is gone now. A reference left behind keeps its objects in the
            // repository for good; removing it takes no work with it (see GitService.DeleteSnapshotAsync).
            if (turn.SnapshotRef.Length == 0 || turn.Project.Length == 0 || git is null) continue;
            try { await git.DeleteSnapshotAsync(turn.Project, turn.SnapshotRef, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A reference that cannot be removed leaves the undo done; it is only storage.
            }
        }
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
