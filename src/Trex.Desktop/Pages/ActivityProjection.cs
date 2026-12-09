using Trex.Core.Sessions;

namespace Trex.Desktop.Pages;

/// <summary>How a finished task ended, independent of the words used to show it.</summary>
public enum ActivityOutcome { Recorded, Completed, OutputReady, OutputReadyReviewIncomplete, CouldNotStart, Failed, ReviewNeeded, Stopped, Interrupted }

/// <summary>A lossless presentation group. Counts describe retained evidence, never inferred execution.</summary>
public sealed record ActivityGroup(string Category, string Title, IReadOnlyList<RuntimeEvent> Events)
{
    public override string ToString() => Title;
    public string Id => Events[0].Id;
    public RuntimeEvent Representative => Events.FirstOrDefault(item => item.Kind == RuntimeEventKind.Error && item.NativeType == "provider_failure" && item.Diagnostics.Length > 0)
        ?? Events.LastOrDefault(item => item.Kind != RuntimeEventKind.CommandOutput) ?? Events[^1];
    // A step's state says what happened, not which number the program returned (finding 222).
    public string State => Representative.ExitCode is { } code && code != 0 ? "The command failed" : Representative.State;
}

public static class ActivityProjection
{
    /// <summary>The outcome of a finished task. Screens choose icons and colours from this value, not from its label.</summary>
    public static ActivityOutcome Outcome(RuntimeEvent item) => item.State switch
    {
        "OutputReadyReviewIncomplete" => ActivityOutcome.OutputReadyReviewIncomplete,
        "Complete" or "CompleteWithFallback" when item.OutputReady => ActivityOutcome.OutputReady,
        "Complete" or "CompleteWithFallback" => ActivityOutcome.Completed,
        // A request that never started is not a failed piece of work: nothing ran, so the row is named for what it is.
        "StartFailed" => ActivityOutcome.CouldNotStart,
        "Failed" => ActivityOutcome.Failed,
        "Partial" or "Unverified" => ActivityOutcome.ReviewNeeded,
        // Stopped is the person's own act. A run that ended without them is a different ending and gets its own value, so
        // no screen can say "Stopped by you" over it.
        "Cancelled" or "Declined" => ActivityOutcome.Stopped,
        "Interrupted" => ActivityOutcome.Interrupted,
        _ => ActivityOutcome.Recorded,
    };

    public static string OutcomeLabel(RuntimeEvent item) => item.State == "Declined" ? RunOutcomeWords.Declined : Outcome(item) switch
    {
        // The verdict the run recorded, word for word: this screen does not write its own version of it.
        ActivityOutcome.OutputReadyReviewIncomplete when item.Title.Length > 0 => item.Title,
        ActivityOutcome.OutputReadyReviewIncomplete => SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete),
        // One word per run, from the four in RunOutcomeWords, with the detail after a separator. Only the person's own
        // stop may say "Stopped by you": a run that ended without them is Incomplete.
        ActivityOutcome.OutputReady => RunOutcomeWords.Completed + " · output ready",
        ActivityOutcome.Completed => RunOutcomeWords.Completed,
        ActivityOutcome.CouldNotStart => RunOutcomeWords.For("StartFailed"),
        ActivityOutcome.Failed => RunOutcomeWords.Failed,
        ActivityOutcome.ReviewNeeded => RunOutcomeWords.Incomplete + " · needs a review",
        ActivityOutcome.Stopped => RunOutcomeWords.StoppedByYou,
        ActivityOutcome.Interrupted => RunOutcomeWords.Incomplete,
        _ => RunOutcomeWords.Incomplete,
    };

    /// <summary>A finished task that needs the user's eye: it failed or its result needs review.</summary>
    public static bool NeedsAttention(RuntimeEvent item) => Outcome(item) is ActivityOutcome.Failed or ActivityOutcome.ReviewNeeded or ActivityOutcome.CouldNotStart;

    public static IReadOnlyList<ActivityGroup> Build(IReadOnlyList<RuntimeEvent> events)
    {
        // Groups accumulate into a list and materialise once at the end, so a merge never reallocates the group's array.
        var built = new List<(string Category, string Title, List<RuntimeEvent> Events)>();
        // An explicit provider operation identity is required. Similar error text is not proof of one incident, and the
        // index keeps matching constant instead of scanning every group for each incident.
        var incidents = new Dictionary<(string, string, string, string, string, string, RuntimeEventSource), int>();
        var current = new List<RuntimeEvent>();
        foreach (var item in events)
        {
            if (current.Count > 0 && !CanMerge(current[^1], item)) Flush();
            current.Add(item);
        }
        Flush();
        return built.Select(group => new ActivityGroup(group.Category, group.Title, group.Events.ToArray())).ToArray();

        void Flush()
        {
            if (current.Count == 0) return;
            var first = current[0];
            if (first.Kind == RuntimeEventKind.Error && first.NativeId.Length > 0)
            {
                var key = (first.SessionId, first.RunId, first.TaskId, first.Agent, first.Provider, first.NativeId, first.Source);
                if (incidents.TryGetValue(key, out var index))
                {
                    built[index].Events.AddRange(current);
                    current.Clear(); return;
                }
                incidents[key] = built.Count;
            }
            built.Add((Category(first.Kind), Title(current.ToArray()), new List<RuntimeEvent>(current)));
            current.Clear();
        }
    }

    public static bool IsProtocol(string value)
    {
        var text = value.TrimStart();
        return (text.StartsWith('{') || text.StartsWith('[')) && (text.Contains("\":") || text.Contains("\" :"));
    }

    public static bool IsInitialization(RuntimeEvent item) => item.NativeType.Contains("initializ", StringComparison.OrdinalIgnoreCase)
        || item.NativeType is "system.init" or "session.started" || item.Kind == RuntimeEventKind.Status && IsProtocol(item.Title);

    public static string DisplayTitle(ActivityGroup group)
    {
        var first = group.Events[0];
        if (IsInitialization(first)) return (first.Provider.Length > 0 ? first.Provider + " · " : "") + "Provider initialization";
        return IsProtocol(group.Title) ? Category(first.Kind) + " · Evidence recorded" : Trex.Core.Runtime.Redactor.Redact(group.Title);
    }

    private static bool CanMerge(RuntimeEvent previous, RuntimeEvent next)
    {
        if (previous.SessionId != next.SessionId || previous.RunId != next.RunId || previous.TaskId != next.TaskId ||
            previous.Agent != next.Agent || previous.Provider != next.Provider || previous.Model != next.Model || previous.ParentId != next.ParentId || previous.Source != next.Source ||
            Category(previous.Kind) != Category(next.Kind)) return false;
        return next.Kind switch
        {
            RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged or RuntimeEventKind.SkillUsed or RuntimeEventKind.Status or RuntimeEventKind.MemoryRead or RuntimeEventKind.UsageUpdated => true,
            RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted =>
                previous.NativeId.Length > 0 && previous.NativeId == next.NativeId && previous.Kind != RuntimeEventKind.CommandCompleted && next.Kind != RuntimeEventKind.CommandStarted,
            RuntimeEventKind.TestCompleted => previous.Kind == RuntimeEventKind.TestStarted && previous.NativeId.Length > 0 && previous.NativeId == next.NativeId,
            _ => false,
        };
    }

    /// <summary>A row about an approval reads as waiting only while it still is one. A finished approval is not a wait.</summary>
    public static string Category(RuntimeEvent item) =>
        item.Kind == RuntimeEventKind.ApprovalRequired && item.State.Length > 0 && item.State != "Waiting" ? "Approval answered" : Category(item.Kind);

    public static string Category(RuntimeEventKind kind) => kind switch
    {
        RuntimeEventKind.RequestStarted => "Task",
        RuntimeEventKind.PlanCreated or RuntimeEventKind.TeamSelected => "Planning task",
        RuntimeEventKind.MemoryRead => "Reading project memory",
        RuntimeEventKind.SkillUsed => "Workflow context",
        RuntimeEventKind.FileRead => "Inspecting project files",
        RuntimeEventKind.FileChanged => "Changes",
        RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted => "Using terminal",
        RuntimeEventKind.TestStarted or RuntimeEventKind.TestCompleted => "Running tests",
        RuntimeEventKind.ReviewStarted or RuntimeEventKind.ReviewFinding => "Reviewing changes",
        RuntimeEventKind.ApprovalRequired => "Waiting for approval",
        RuntimeEventKind.AgentStarted or RuntimeEventKind.AgentCompleted => "Agent work",
        RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted => "Delegated work",
        RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.McpCall => "Using tools",
        RuntimeEventKind.DownloadChanged => "Downloads",
        RuntimeEventKind.Error => "Needs attention",
        RuntimeEventKind.Retry => "Retrying work",
        RuntimeEventKind.TaskCompleted => "Task outcome",
        RuntimeEventKind.OutputReady => "Deliverables",
        RuntimeEventKind.UsageUpdated => "Provider usage",
        _ => "Progress",
    };

    private static string Title(RuntimeEvent[] items)
    {
        var first = items[0];
        if (first.Kind == RuntimeEventKind.TaskCompleted) return OutcomeLabel(first) + " · Result in Home";
        if (first.Kind == RuntimeEventKind.FileRead)
        {
            var count = items.Where(item => item.Path.Length > 0).Select(item => item.Path).Distinct(StringComparer.Ordinal).Count();
            return count > 0 ? $"Inspected {count} project file{(count == 1 ? "" : "s")}" : $"{items.Length} file inspection {(items.Length == 1 ? "event" : "events")}";
        }
        if (first.Kind == RuntimeEventKind.SkillUsed) return $"{items.Length} workflow context {(items.Length == 1 ? "entry" : "entries")} supplied";
        if (items.Length > 1 && first.Kind == RuntimeEventKind.Status) return items[^1].Title.Length > 0 ? items[^1].Title : "Provider progress";
        if (items.Length > 1 && first.Kind == RuntimeEventKind.MemoryRead) return $"Read project memory · {items.Length} context selections";
        if (first.Kind == RuntimeEventKind.CommandOutput) return "Command output";
        return first.Title.Length > 0 ? first.Title : Category(first.Kind);
    }
}
