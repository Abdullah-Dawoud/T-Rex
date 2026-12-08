using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The word and the colour for a plan step, in one place. The bar and the plan view each had their own table and
/// disagreed on three of the nine statuses - a finished step was "Finished" in the bar and "Completed" in the row, a
/// stopped one was "Skipped" in the bar and "Cancelled" in the row, and one being checked was "Running" in the bar and
/// "Awaiting verification" in the row - so the same step read two ways on two screens.
/// </summary>
public static class PlanStatusWords
{
    /// <summary>No default arm: a status added later has to be given a word here rather than inheriting one by accident.</summary>
    public static (string Text, Tone Tone) Look(PlanStatus status) => status switch
    {
        PlanStatus.Completed => ("Finished", Tone.Success),
        PlanStatus.Running => ("Running", Tone.Accent),
        PlanStatus.AwaitingVerification => ("Awaiting verification", Tone.Info),
        PlanStatus.Waiting => ("Waiting", Tone.Info),
        PlanStatus.Pending => ("Pending", Tone.Neutral),
        PlanStatus.Failed => ("Failed", Tone.Danger),
        PlanStatus.Blocked => ("Blocked", Tone.Warning),
        PlanStatus.Cancelled => ("Stopped", Tone.Neutral),
        PlanStatus.Skipped => ("Skipped", Tone.Neutral),
    };
}
