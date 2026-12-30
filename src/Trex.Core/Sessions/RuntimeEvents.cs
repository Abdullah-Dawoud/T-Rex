using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Core.Sessions;

public enum RuntimeEventKind
{
    Status, RequestStarted, TeamSelected, AgentStarted, AgentCompleted, SubAgentStarted, SubAgentCompleted,
    PlanCreated, MemoryRead, SkillUsed, ToolStarted, ToolCompleted, McpCall, FileRead, FileChanged,
    CommandStarted, CommandOutput, CommandCompleted, TestStarted, TestCompleted, ReviewStarted,
    ReviewFinding, ApprovalRequired, Retry, Error, UsageUpdated, TaskCompleted, ApprovalUsed, OutputReady, DownloadChanged,
}

public enum RuntimeEventSource { Trex, Provider, Agent, FileWatcher, Synthetic }

/// <summary>Public operational evidence only. Never contains private reasoning or whole provider payloads.</summary>
public sealed record RuntimeEvent
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string SessionId { get; init; } = "";
    public long Sequence { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    public RuntimeEventKind Kind { get; init; }
    public RuntimeEventSource Source { get; init; }
    public string Agent { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    public string TaskId { get; init; } = "";
    public string RunId { get; init; } = "";
    public string ParentId { get; init; } = "";
    public string NativeId { get; init; } = "";
    public string NativeType { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Path { get; init; } = "";
    /// <summary>A reported browser navigation address, never inferred from terminal prose.</summary>
    public string Url { get; init; } = "";
    public string State { get; init; } = "";
    public string FailureStage { get; init; } = "";
    public string Diagnostics { get; init; } = "";
    public string Command { get; init; } = "";
    /// <summary>What the agent said the command is for, in its own words.</summary>
    public string Purpose { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public string? Stdout { get; init; }
    public string? Stderr { get; init; }
    /// <summary>
    /// The run produced a deliverable result. Screens classify a finished run from this fact rather than from the sentence in
    /// <see cref="Title"/>: a comparison against a sentence breaks silently when the sentence is reworded, and it already had.
    /// </summary>
    public bool OutputReady { get; init; }
    public bool OutputTruncated { get; init; }
    public int? ExitCode { get; init; }
    public double? Seconds { get; init; }
    public UsageReport? Usage { get; init; }
}

public static class RuntimeEvents
{
    public const int MaximumEvents = 2000;
    public const int MaximumDetail = 8000;
    /// <summary>
    /// Weight budget for the retained events. A cap on the count alone let two thousand events of eight kilobytes each hold tens of megabytes
    /// of command output in the session model, and that text is written out again on every save. The oldest events go first.
    /// </summary>
    public const int MaximumRetainedCharacters = 8_000_000;

    /// <summary>
    /// A status event that carries a recovery meaning: the call was stopped, the provider went quiet, or the engine reconnected and resumed it.
    /// Screens keep these visible while ordinary status noise stays hidden, and the engine emits them through this one definition so the two
    /// cannot drift apart.
    /// </summary>
    public static bool IsRecoveryStep(RuntimeEvent item) => item.Kind == RuntimeEventKind.Status
        && (item.NativeType is "provider_stalled" or "provider_inactivity" or "provider_reconnect" or "provider_reconnected" or "provider_continuation"
            || (item.NativeType.StartsWith("provider_", StringComparison.Ordinal) && item.State is "Failed" or "Warning"));
    /// <summary>
    /// The scheduler waits still open: per task, its last wait decides, so a wait closed by "Wait ended" is no longer pending. The Activity
    /// list draws a wait row only for these, and the store closes the ones a killed run left behind through this same definition, so the row
    /// and the record cannot disagree about whether somebody is still waiting.
    /// </summary>
    public static IReadOnlyList<RuntimeEvent> PendingWaits(IEnumerable<RuntimeEvent> events) => events
        .Where(item => item.Kind == RuntimeEventKind.Status && item.NativeType == "scheduler_wait")
        .GroupBy(item => item.TaskId).Select(group => group.Last()).Where(item => item.State == "Waiting").ToArray();

    /// <summary>
    /// The title an approval is recorded with while it asks the person to decide. A decision is a second titled event, not a state change on
    /// the first: session 20261209-064446-c2aac3 records the ask as "Waiting for your approval to change files" and the answer as "You allowed
    /// file changes", both with no state at all, so matching on a "Waiting" state finds nothing and the title is what tells the two apart.
    /// </summary>
    public static bool AsksForApproval(string title) => title.StartsWith("Waiting for your approval", StringComparison.Ordinal);

    /// <summary>A title or a state that records what the person answered, in the words the engine writes.</summary>
    public static bool RecordsApprovalDecision(string title, string state) => state is "Expired" or "Allowed" or "Denied"
        || title.StartsWith("You allowed", StringComparison.Ordinal) || title.StartsWith("You did not allow", StringComparison.Ordinal)
        || title.StartsWith("You refused", StringComparison.Ordinal) || title.StartsWith("You stopped the request", StringComparison.Ordinal);

    public static RuntimeEvent Append(Session session, RuntimeEvent item)
    {
        lock (session)
        {
            if (item.SessionId.Length > 0 && item.SessionId != session.Id) throw new ArgumentException("Event belongs to another session.");
            var next = item with
            {
                SessionId = session.Id, Sequence = ++session.EventSequence,
                Title = Clean(item.Title, 500), Detail = Clean(item.Detail, MaximumDetail), Path = Clean(item.Path, 2000), Url = Clean(item.Url, 2000),
                Agent = Clean(item.Agent, 200), Provider = Clean(item.Provider, 200), Model = Clean(item.Model, 200),
                NativeType = Clean(item.NativeType, 120), State = Clean(item.State, 120), Usage = item.Usage?.Sanitized(),
                FailureStage = Clean(item.FailureStage, 120), Diagnostics = Clean(item.Diagnostics, MaximumDetail),
                Command = Clean(item.Command, 2000), WorkingDirectory = Clean(item.WorkingDirectory, 2000),
                Stdout = item.Stdout is null ? null : Clean(item.Stdout, MaximumDetail), Stderr = item.Stderr is null ? null : Clean(item.Stderr, MaximumDetail),
                OutputTruncated = item.OutputTruncated || item.Detail.Length > MaximumDetail || item.Stdout?.Length > MaximumDetail || item.Stderr?.Length > MaximumDetail,
                Id = Clean(item.Id, 200), RunId = Clean(item.RunId, 200), TaskId = Clean(item.TaskId, 200), ParentId = Clean(item.ParentId, 400), NativeId = Clean(item.NativeId, 200),
            };
            session.Events.Add(next);
            Trim(session);
            return next;
        }
    }

    /// <summary>Drops the oldest events until the count and the total text are both inside their caps.</summary>
    private static void Trim(Session session)
    {
        var total = RetainedCharacters(session.Events);
        var removed = 0;
        while (session.Events.Count - removed > 1 && (session.Events.Count - removed > MaximumEvents || total > MaximumRetainedCharacters))
        {
            total -= Weight(session.Events[removed]);
            removed++;
        }
        if (removed == 0) return;
        session.Events.RemoveRange(0, removed);
        session.DroppedEvents += removed;
    }

    /// <summary>Characters of event text the session holds: the fields a verbose command fills.</summary>
    public static long RetainedCharacters(IReadOnlyList<RuntimeEvent> events)
    {
        long total = 0;
        foreach (var item in events) total += Weight(item);
        return total;
    }

    private static int Weight(RuntimeEvent item) =>
        item.Title.Length + item.Detail.Length + item.Diagnostics.Length + item.Command.Length + item.Path.Length
        + item.Url.Length + item.WorkingDirectory.Length + (item.Stdout?.Length ?? 0) + (item.Stderr?.Length ?? 0);
    public static RuntimeEvent[] Snapshot(Session session) { lock (session) return session.Events.ToArray(); }

    /// <summary>
    /// Ends an approval wait on the row that started it: the row that said "Waiting" becomes the row that says how it ended, in place, so a
    /// list that shows every recorded event can never keep claiming that someone is being waited on after the wait is over. When no waiting
    /// row exists the ending is appended, so an outcome is never lost.
    /// </summary>
    public static void Resolve(Session session, string nativeId, string state, string detail,
        string title = "", string taskId = "", string provider = "")
    {
        lock (session)
        {
            var index = session.Events.FindLastIndex(item => item.NativeType == "host_approval" && item.NativeId == nativeId && item.State == "Waiting");
            if (index >= 0)
            {
                session.Events[index] = session.Events[index] with { Kind = RuntimeEventKind.ApprovalUsed, State = Clean(state, 120), Detail = Clean(detail, MaximumDetail) };
                return;
            }
        }
        Append(session, new() { Kind = RuntimeEventKind.ApprovalUsed, NativeType = "host_approval", NativeId = nativeId,
            Title = title, TaskId = taskId, Provider = provider, State = state, Detail = detail });
    }
    public static string SourceLabel(RuntimeEventSource source) => source switch
    {
        RuntimeEventSource.Provider => "Reported by provider", RuntimeEventSource.Agent => "Reported by agent",
        RuntimeEventSource.FileWatcher => "Observed file comparison", RuntimeEventSource.Synthetic => "Synthetic / demo",
        _ => "Observed by T-Rex",
    };
    private static string Clean(string text, int limit)
    {
        var safe = Redactor.Redact(text);
        return safe.Length > limit ? safe[..limit] : safe;
    }
}
