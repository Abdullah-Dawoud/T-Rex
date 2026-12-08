namespace Trex.Core.Sessions;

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
    public const string OutputReadyReviewing = "Output ready · reviewing";
    public const string OutputSavedChecking = "Output saved · checking the rest";
    public const string SavedWork = "Saved work";
    public const string Stopping = "Stopping";

    public static string Label(Session session, IReadOnlyList<RuntimeEvent> events, bool live)
    {
        lock (session)
        {
            if (!live && SessionStatusText.IsActive(session.Status)) return SavedWork;
            if (!live || session.Status != SessionStatus.Running)
                return session.Status switch
                {
                    SessionStatus.Complete or SessionStatus.CompleteWithFallback => session.Outcome?.ProductionReady == true ? OutputReady : Finished,
                    SessionStatus.WaitingForApproval or SessionStatus.WaitingForInput => Waiting,
                    SessionStatus.Partial or SessionStatus.Unverified => NeedsReview,
                    SessionStatus.Stopping => Stopping,
                    _ => SessionStatusText.Label(session.Status),
                };
            var latest = events.LastOrDefault(item => item.Kind is RuntimeEventKind.ReviewStarted or RuntimeEventKind.OutputReady
                || item.Kind == RuntimeEventKind.AgentStarted && item.TaskId.Length > 0);
            return latest?.Kind switch
            {
                RuntimeEventKind.ReviewStarted => events.Any(item => item.Kind == RuntimeEventKind.OutputReady && item.TaskId.Length == 0)
                    ? OutputReadyReviewing : Reviewing,
                RuntimeEventKind.OutputReady => latest.TaskId.Length == 0 ? OutputReady : OutputSavedChecking,
                _ when session.Tasks.Count > 0 && session.Tasks.All(task => task.State == TaskState.Queued) => Queued,
                _ => Working,
            };
        }
    }
}
