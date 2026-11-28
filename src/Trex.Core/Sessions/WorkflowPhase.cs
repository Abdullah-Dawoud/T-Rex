namespace Trex.Core.Sessions;

/// <summary>User-facing phase derived from persisted execution state and evidence.</summary>
public static class WorkflowPhase
{
    public static string Label(Session session, IReadOnlyList<RuntimeEvent> events, bool live)
    {
        lock (session)
        {
            if (!live && SessionStatusText.IsActive(session.Status)) return "Saved work";
            if (!live || session.Status != SessionStatus.Running)
                return session.Status switch
                {
                    SessionStatus.Complete or SessionStatus.CompleteWithFallback => session.Outcome?.ProductionReady == true ? "Output Ready" : "Completed",
                    SessionStatus.WaitingForApproval or SessionStatus.WaitingForInput => "Waiting",
                    SessionStatus.Partial or SessionStatus.Unverified => "Review needed",
                    _ => SessionStatusText.Label(session.Status),
                };
            var latest = events.LastOrDefault(item => item.Kind is RuntimeEventKind.ReviewStarted or RuntimeEventKind.OutputReady
                || item.Kind == RuntimeEventKind.AgentStarted && item.TaskId.Length > 0);
            return latest?.Kind switch
            {
                RuntimeEventKind.ReviewStarted => events.Any(item => item.Kind == RuntimeEventKind.OutputReady && item.TaskId.Length == 0)
                    ? "Output Ready · Reviewing" : "Reviewing",
                RuntimeEventKind.OutputReady => latest.TaskId.Length == 0 ? "Output Ready" : "Output saved · Checking remaining work",
                _ when session.Tasks.Count > 0 && session.Tasks.All(task => task.State == TaskState.Queued) => "Queued",
                _ => "Working",
            };
        }
    }
}
