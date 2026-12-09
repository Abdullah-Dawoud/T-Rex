namespace Trex.Core.Sessions;

/// <summary>
/// The phase of a request, as a value and as the words a person reads. Screens decide on <see cref="WorkflowStage"/>, never on the words:
/// a comparison against a label is silent when the label changes, and the screen then simply stops warning. <see cref="Unknown"/> is the
/// one stage nobody taught a screen about, and it is meant to be rendered as unknown rather than as an ordinary state.
/// </summary>
public enum WorkflowStage
{
    Unknown, SavedWork, Working, Waiting, Stopping, Queued, Reviewing, ReviewNeeded, Completed, OutputReady, OutputReadyReviewing,
    OutputSavedChecking, Failed, Paused, Cancelled, Interrupted, StartFailed,
}

/// <summary>User-facing phase derived from persisted execution state and evidence.</summary>
public static class WorkflowPhase
{
    // The words this label can return. Consumers compare against these rather than against copies of the text, so a
    // change here cannot leave a screen matching a word that is no longer produced.
    public const string Working = "Working";
    public const string Queued = "Queued";
    public const string Waiting = "Waiting";
    public const string Reviewing = "Reviewing";
    public const string Finished = "Finished";
    public const string NeedsReview = "Needs a review";
    public const string OutputReady = "Output ready";
    public const string OutputReadyReviewing = "Reviewing the saved result";
    public const string OutputSavedChecking = "Checking the rest";
    public const string SavedWork = "Saved work";
    public const string Stopping = "Stopping";

    /// <summary>The stage and the words for it, decided once, in one place.</summary>
    public static (WorkflowStage Stage, string Label) Describe(Session session, IReadOnlyList<RuntimeEvent> events, bool live)
    {
        lock (session)
        {
            if (!live && SessionStatusText.IsActive(session.Status))
            {
                // Nothing is running this chat, so "running" is history, not a live state. What it stopped on is the difference between
                // "still working" and a dead end: a question or an approval that nobody can answer now has to be said in words. The
                // tester met this as "Saved work · Planning the work" with a Reply box and nothing saying what it was waiting for.
                var waiting = session.Question is { Completed: false } ? "Stopped waiting for your answer"
                    : session.Events.Any(item => item.Kind == RuntimeEventKind.ApprovalRequired && item.State == "Waiting")
                        ? "Stopped waiting for your approval"
                        : SavedWork;
                return (WorkflowStage.SavedWork, waiting);
            }
            if (!live || session.Status != SessionStatus.Running)
                return session.Status switch
                {
                    // A clean pass is Finished whether or not it produced files: what it saved is said by the headline and the result card.
                    SessionStatus.Complete or SessionStatus.CompleteWithFallback => (WorkflowStage.Completed, Finished),
                    SessionStatus.WaitingForApproval or SessionStatus.WaitingForInput => (WorkflowStage.Waiting, Waiting),
                    SessionStatus.Partial or SessionStatus.Unverified => (WorkflowStage.ReviewNeeded, NeedsReview),
                    // A stop the app is still confirming is its own phase, not an ordinary running row.
                    SessionStatus.Stopping => (WorkflowStage.Stopping, Stopping),
                    SessionStatus.Failed => (WorkflowStage.Failed, SessionStatusText.Label(session.Status)),
                    SessionStatus.Paused => (WorkflowStage.Paused, SessionStatusText.Label(session.Status)),
                    SessionStatus.Cancelled => (WorkflowStage.Cancelled, SessionStatusText.Label(session.Status, declined: session.EndedByDenial)),
                    SessionStatus.Interrupted => (WorkflowStage.Interrupted, SessionStatusText.Label(session.Status)),
                    SessionStatus.StartFailed => (WorkflowStage.StartFailed, SessionStatusText.Label(session.Status)),
                    // A delivered result whose review did not finish is still a delivered result (finding 218): the review outcome is detail.
                    SessionStatus.OutputReadyReviewIncomplete => (WorkflowStage.OutputReady, SessionStatusText.Label(session.Status)),
                    SessionStatus.ExecutionReview => (WorkflowStage.ReviewNeeded, SessionStatusText.Label(session.Status)),
                    _ => (WorkflowStage.Unknown, SessionStatusText.Label(session.Status)),
                };
            var latest = events.LastOrDefault(item => item.Kind is RuntimeEventKind.ReviewStarted or RuntimeEventKind.OutputReady
                || item.Kind == RuntimeEventKind.AgentStarted && item.TaskId.Length > 0);
            return latest?.Kind switch
            {
                RuntimeEventKind.ReviewStarted => events.Any(item => item.Kind == RuntimeEventKind.OutputReady && item.TaskId.Length == 0)
                    ? (WorkflowStage.OutputReadyReviewing, OutputReadyReviewing) : (WorkflowStage.Reviewing, Reviewing),
                RuntimeEventKind.OutputReady => latest.TaskId.Length == 0
                    ? (WorkflowStage.OutputReady, OutputReady) : (WorkflowStage.OutputSavedChecking, OutputSavedChecking),
                _ when session.Tasks.Count > 0 && session.Tasks.All(task => task.State == TaskState.Queued) => (WorkflowStage.Queued, Queued),
                _ => (WorkflowStage.Working, Working),
            };
        }
    }

    /// <summary>The words alone, for the screens that only print them.</summary>
    public static string Label(Session session, IReadOnlyList<RuntimeEvent> events, bool live) => Describe(session, events, live).Label;

    /// <summary>A phase that needs the person's attention: the run failed or its result needs a review.</summary>
    public static bool IsFailure(WorkflowStage stage) => stage is WorkflowStage.Failed or WorkflowStage.ReviewNeeded;

    /// <summary>A phase where the work is waiting on the person rather than on the provider.</summary>
    public static bool IsWaiting(WorkflowStage stage) => stage is WorkflowStage.Waiting;

    /// <summary>The words shown for a phase nobody taught the screen about. It must not read as an ordinary state.</summary>
    public const string Unrecognised = "Unrecognised phase";
}
