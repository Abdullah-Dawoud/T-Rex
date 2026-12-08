using Trex.Core.Sessions;

namespace Trex.Desktop.Pages;

/// <summary>
/// The sentence under the phase word: what the person can do next. It decides on <see cref="WorkflowStage"/>, never on the
/// words that show the stage, because a comparison against a label goes silent when the label changes and the screen then
/// quietly stops saying anything useful.
/// </summary>
public static class WorkflowPhaseHeadline
{
    /// <summary>
    /// The sentence for a stage, or an empty string when the sentence has to come from the run's own evidence: a working
    /// run shows the step it is on, so the caller keeps that arm rather than this function inventing a generic line for it.
    /// </summary>
    /// <param name="stopUnconfirmed">A stop the app has asked for and the agent has not yet confirmed.</param>
    /// <param name="savedFiles">How many files the run saved, so a finished run can point at them instead of at a review.</param>
    public static string For(WorkflowStage stage, bool stopUnconfirmed = false, int savedFiles = 0) => stage switch
    {
        WorkflowStage.Waiting => "Your attention is needed",
        WorkflowStage.Paused => "Work is paused",
        WorkflowStage.Completed => savedFiles > 0 ? HomeLiveProjection.SavedFilesHeadline(savedFiles) : "Review the result below",
        WorkflowStage.Stopping => stopUnconfirmed
            ? "Still stopping. The agent has not confirmed, and its process may still be finishing."
            : "Stopping. Waiting for the agent to confirm.",
        WorkflowStage.Failed => "This task needs attention",
        WorkflowStage.Interrupted => "Work stopped before completion",
        WorkflowStage.Cancelled => "Work cancelled",
        WorkflowStage.Reviewing => "Checking the saved result",
        WorkflowStage.ReviewNeeded => "Review the task outcome",
        WorkflowStage.OutputReady => "Saved files are available",
        WorkflowStage.OutputReadyReviewing => "Saved files are available while review runs",
        WorkflowStage.OutputSavedChecking => "Saved files are available while the rest is checked",
        _ => "",
    };

    /// <summary>
    /// The stages this function deliberately leaves to the caller: the run's own evidence says more than a fixed sentence
    /// can. A stage that is not in this set and has no sentence is a stage nobody decided about.
    /// </summary>
    public static IReadOnlySet<WorkflowStage> LeftToEvidence { get; } = new HashSet<WorkflowStage>
    {
        WorkflowStage.Working, WorkflowStage.Queued, WorkflowStage.SavedWork, WorkflowStage.Unknown, WorkflowStage.StartFailed,
    };
}
