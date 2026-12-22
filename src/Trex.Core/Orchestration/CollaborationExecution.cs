using System.Text.RegularExpressions;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>Smallest execution shape inferred from the current request and task plan.</summary>
public enum CollaborationStrategy
{
    SingleAgent,
    Sequential,
    Parallel,
    Specialist,
    GeneratorReviewer,
    OrchestratorWorkers,
}

/// <summary>A concise, evidence-bounded explanation of an inferred execution shape.</summary>
public sealed record CollaborationDecision(CollaborationStrategy Strategy, string Explanation);

/// <summary>Request-wide ceilings for observable T-Rex work; unknown provider usage remains unknown.</summary>
public sealed record CollaborationBudget
{
    public int MaximumInvocations { get; init; } = 48;
    public TimeSpan MaximumElapsed { get; init; } = Timeout.InfiniteTimeSpan;
    public TimeSpan MaximumPlanning { get; init; } = Timeout.InfiniteTimeSpan;
    public TimeSpan MaximumReview { get; init; } = Timeout.InfiniteTimeSpan;
    public int MaximumPromptCharacters { get; init; } = 500_000;
    public long MaximumTotalPromptCharacters { get; init; } = 5_000_000;
    /// <summary>New tokens (see RequestEngine.NewTokens): a stop for a run that has gone wild, well above what a long team job uses.</summary>
    public long MaximumObservedTokens { get; init; } = 5_000_000;
    public int MaximumToolEvents { get; init; } = 2048;
    public int MaximumTasks { get; init; } = 128;
}

/// <summary>Durable data needed to dispatch and assess one delegated task.</summary>
public sealed class DelegatedTaskContract
{
    public string Id { get; set; } = "";
    public string Objective { get; set; } = "";
    public string AssignedAgent { get; set; } = "";
    public List<string> Capabilities { get; set; } = [];
    public List<string> InputTaskIds { get; set; } = [];
    public List<string> InputArtifacts { get; set; } = [];
    public List<string> OwnedPaths { get; set; } = [];
    public List<string> AllowedTools { get; set; } = [];
    public List<string> AcceptanceCriteria { get; set; } = [];
    public DateTimeOffset? Deadline { get; set; }
    public int Attempt { get; set; }
    public string CompletionEvidence { get; set; } = "";
    public string ObjectiveAssessment { get; set; } = "Not independently assessed; provider completion is a claim.";
    public List<string> OutputArtifacts { get; set; } = [];
    public Dictionary<string, string> OutputFingerprints { get; set; } = [];
    public Dictionary<string, string> InputFingerprints { get; set; } = [];
    public string InputIntegrityIssue { get; set; } = "";
    public string State { get; set; } = "Pending";
}

/// <summary>
/// Pure strategy inference over user intent and the concrete task graph. It does
/// not establish provider readiness, permissions, or that a plan's claims are true.
/// </summary>
public static class CollaborationExecution
{
    private const NeededCapability SpecialistNeeds = NeededCapability.RunShell
        | NeededCapability.Browser | NeededCapability.LocalWeb | NeededCapability.ComputerControl
        | NeededCapability.ExternalNetwork | NeededCapability.OutsideFiles | NeededCapability.AppControl
        | NeededCapability.Mcp | NeededCapability.ExternalCommunication | NeededCapability.Destructive;

    public static CollaborationDecision Decide(RequestIntent intent, IReadOnlyList<TaskItem> tasks,
        int maxParallel, bool isolatedText = false)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(tasks);

        var active = tasks.Where(task => task.State is not (TaskState.Done or TaskState.Cancelled or TaskState.Skipped)).ToArray();
        if (isolatedText)
            return new(CollaborationStrategy.SingleAgent,
                "The request is identified as one isolated text task; one capable agent can execute it, subject to normal permission and output checks.");

        if (HasDependentReview(active, tasks))
            return new(CollaborationStrategy.GeneratorReviewer,
                "The task plan contains a review task that depends on produced work; preserve the handoff and verify both outputs.");

        if (active.Length >= 3)
            return new(CollaborationStrategy.OrchestratorWorkers,
                $"The current plan contains {active.Length} active tasks; coordinate workers through the existing dependency scheduler and budget.");

        if (active.Any(task => task.Dependencies.Count > 0))
            return new(CollaborationStrategy.Sequential,
                "The current task plan has dependencies; run each task after its prerequisites complete.");

        if (active.Length > 1 && maxParallel > 1)
            return new(CollaborationStrategy.Parallel,
                $"The current plan has {active.Length} independent tasks and parallel capacity {maxParallel}; retain conflict and permission checks.");

        if ((intent.Needs & SpecialistNeeds) != 0)
            return new(CollaborationStrategy.Specialist,
                $"The request declares specialized needs ({string.Join(", ", RequestIntent.Each(intent.Needs & SpecialistNeeds))}); verify a compatible ready destination and permissions before dispatch.");

        if (active.Length > 1)
            return new(CollaborationStrategy.Sequential,
                "The current plan has multiple independent tasks but no parallel capacity; run them one at a time.");

        return new(CollaborationStrategy.SingleAgent,
            active.Length == 1
                ? "The current plan contains one task; one capable agent is sufficient unless dispatch evidence requires a specialist or reviewer."
                : "No task plan is present yet; keep this decision provisional and expand beyond one capable agent only when actual task dependencies or specialist needs justify it.");
    }

    private static bool HasDependentReview(IReadOnlyList<TaskItem> tasks, IReadOnlyList<TaskItem> plan)
    {
        var ids = plan.Where(task => task.State is not (TaskState.Cancelled or TaskState.Skipped)).Select(task => task.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return tasks.Any(task => IsReviewTask(task)
            && task.Dependencies.Any(dependency => ids.Contains(dependency)));
    }

    private static bool IsReviewTask(TaskItem task)
    {
        var description = task.Title + " " + task.Objective;
        return Regex.IsMatch(description, @"\b(review|reviewer|verify|verifier|independent check)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
