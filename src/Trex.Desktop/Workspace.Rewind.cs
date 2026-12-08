using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    /// <summary>Every turn of the conversation on screen, oldest first: the earlier turns, then the current one.</summary>
    internal List<Session> ConversationTurns() =>
        Session is { } current ? Thread.Where(turn => turn.Id != current.Id).Append(current).ToList() : Thread.ToList();

    /// <summary>
    /// Rolls the conversation back to <paramref name="turnId"/> (see <see cref="ConversationRewind"/>) and shows what remains.
    /// With <paramref name="keepTarget"/> the chosen turn stays; without it the turn is removed as well.
    /// Returns the turn to continue from (null when nothing remains), or false when the rewind could not run.
    /// </summary>
    internal async Task<(bool Ok, Session? ContinueFrom)> RewindAsync(string turnId, bool keepTarget, bool restoreFiles)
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
            return (title, turns + ". Project files were not restored: open Activity and use Undo changes, or check the files in Git before you continue.", ToastKind.Error);
        return (title, turns + (filesRestored ? "; project files restored." : "."), ToastKind.Success);
    }
}
