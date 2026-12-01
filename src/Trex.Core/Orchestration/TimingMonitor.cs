using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>The pure rules of the request time budget, apart from the engine's state: which time is exempt and which budget a call spends.</summary>
internal static class TimingMonitor
{
    /// <summary>Time spent waiting for the user or paused does not count against the execution limit.</summary>
    public static double ExemptSeconds(IReadOnlyDictionary<TaskTimingPhase, double> phases) =>
        phases.GetValueOrDefault(TaskTimingPhase.Waiting) + phases.GetValueOrDefault(TaskTimingPhase.Paused);

    /// <summary>The stage budget a call draws on: planning, review, or none (the general execution budget).</summary>
    public static string BudgetPhase(string purpose) => purpose switch
    {
        var value when value.StartsWith("planning", StringComparison.Ordinal) || value.StartsWith("plan repair", StringComparison.Ordinal) => "Planning",
        var value when value.Contains("review", StringComparison.OrdinalIgnoreCase) => "Review",
        _ => "",
    };
}
