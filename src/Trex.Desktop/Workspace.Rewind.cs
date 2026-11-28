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
        Ui?.Toast(keepTarget ? "Rewound to this message" : "Message removed",
            $"{result.Removed.Count} later turn{(result.Removed.Count == 1 ? "" : "s")} removed" + (result.FilesRestored ? "; project files restored." : "."), ToastKind.Success);
        return (true, last);
    }
}
