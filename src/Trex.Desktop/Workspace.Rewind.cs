using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    /// <summary>Every turn of the conversation on screen, oldest first: the earlier turns, then the current one.</summary>
    internal List<Session> ConversationTurns() =>
        Session is { } current ? Thread.Where(turn => turn.Id != current.Id).Append(current).ToList() : Thread.ToList();

    /// <summary>The folder this chat works in: the open project, or the chat's own workspace when it has none.</summary>
    internal string? ChatFolder => Project?.Path
        ?? (Session is { Projectless: true, Project.Length: > 0 } chat && Directory.Exists(chat.Project) ? chat.Project : null);

    /// <summary>What the whole conversation changed in its folder, one row per file, not only what the last reply changed.</summary>
    internal List<FileChange> ChatChanges()
    {
        var folder = ChatFolder;
        var all = new List<FileChange>();
        foreach (var turn in ConversationTurns())
            if (folder is null || SessionStore.SamePath(turn.Project, folder))
                lock (turn) all.AddRange(turn.Changes);
        return all.GroupBy(change => change.Path, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            var last = group.Last();
            // A file the chat created stays "added" however often it was edited afterwards.
            return last.Kind == "modified" && group.Any(change => change.Kind == "added")
                ? new FileChange { Path = last.Path, Kind = "added", Added = last.Added, Removed = last.Removed, Reverted = last.Reverted }
                : last;
        }).ToList();
    }

    /// <summary>
    /// Rolls the conversation back to <paramref name="turnId"/> (see <see cref="ConversationRewind"/>) and shows what remains.
    /// With <paramref name="keepTarget"/> the chosen turn stays; without it the turn is removed as well.
    /// Returns the turn to continue from (null when nothing remains), or false when the rewind could not run.
    /// </summary>
    internal async Task<(bool Ok, Session? ContinueFrom)> RewindAsync(string turnId, bool keepTarget, bool restoreFiles, bool quiet = false)
    {
        if (IsRunning)
        {
            Ui?.Toast("A request is running", "Stop it before changing earlier messages.", ToastKind.Info);
            return (false, null);
        }
        var result = await new ConversationRewind(Core.Sessions, Core.Git)
            .RewindAsync(ConversationTurns(), turnId, keepTarget, Project?.Path, restoreFiles && Project is not null).ConfigureAwait(true);
        var restoreRequested = restoreFiles && Project is not null;
        if (!result.Ok)
        {
            // The files are the reason it stopped, and removing the messages is still the person's decision: offer the same undo without
            // touching the files, with what stays behind said plainly in the question and again on the button.
            if (restoreFiles && result.FilesBlocked && Ui is { } ui
                && await ui.ConfirmAsync(UndoWithoutFiles.Title, UndoWithoutFiles.Message(result.Problem), UndoWithoutFiles.Confirm, UndoWithoutFiles.Cancel).ConfigureAwait(true))
                return await RewindAsync(turnId, keepTarget, restoreFiles: false).ConfigureAwait(true);
            Ui?.Toast("Could not change the conversation", result.Problem, ToastKind.Error);
            return (false, null);
        }
        if (result.Kept.Count == 0)
        {
            ClearSession();
            return (true, null);
        }
        // Reload from the store so the screen shows exactly what is saved, not what was in memory before.
        Session? last = Core.Sessions.Load(result.Kept[^1].Id) ?? result.Kept[^1];
        Session = null; // ShowSession would otherwise treat the same id as already shown
        ShowSession(last);
        if (quiet) return (true, last);
        var toast = RewindToast(keepTarget, result.Removed.Count, restoreRequested, result.FilesRestored);
        Ui?.Toast(toast.Title, toast.Message, toast.Kind);
        return (true, last);
    }

    /// <summary>
    /// The toast a rewind shows. A restore that was asked for and did not happen is an error and says what to do,
    /// because a success message there is the one thing that stops a person checking their files.
    /// </summary>
    internal static (string Title, string Message, ToastKind Kind) RewindToast(bool keepTarget, int removed, bool restoreRequested, bool filesRestored)
    {
        var title = keepTarget ? "Rewound to this message" : "Message removed";
        var turns = $"{removed} later turn{(removed == 1 ? "" : "s")} removed";
        if (restoreRequested && !filesRestored)
            return (title, turns + ". Project files were not restored: open Activity and choose Undo, or check the files in Git before you continue.", ToastKind.Error);
        return (title, turns + (filesRestored ? "; project files restored." : "."), ToastKind.Success);
    }
}

/// <summary>
/// The question asked when an undo's files cannot be put back. It never answers for the person: it says the files are what stopped the
/// undo, offers removing the messages without them, and puts the consequence in the sentence and on the button rather than in a tooltip.
/// </summary>
internal static class UndoWithoutFiles
{
    internal const string Title = "Files cannot be put back";
    internal const string Confirm = "Remove the messages without restoring the files";
    internal const string Cancel = "Cancel";

    internal static string Message(string problem) =>
        problem.TrimEnd() + "\n\n"
        + "Your project files stay exactly as they are now, including any change those turns made; only the messages are removed. "
        + "You can put the files back yourself afterwards.";
}
