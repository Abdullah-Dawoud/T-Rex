using Trex.Core.Orchestration;

namespace Trex.Desktop.Pages;

/// <summary>
/// The two measured facts about an agent, kept apart: what its tasks did, and what its calls cost. They were printed in one
/// block, so an agent with tokens and no finished task read as a contradiction. A token count is not a task count and must not
/// be read as one, and neither fact is invented to make the other look complete.
/// </summary>
public static class AgentUsageText
{
    /// <summary>What the agent's tasks did, and the quota the provider reported. It never mentions tokens.</summary>
    public static string Tasks(AgentCounters counters, double? quotaUsedPercent) =>
        "Measured success rate: " + (counters.SuccessRate is { } rate ? $"{rate:P0} of {counters.Finished} finished tasks" : "no finished task yet")
        + $"\nTasks: {counters.Assigned} assigned, {counters.Completed} completed, {counters.Failed} failed, {counters.Retried} retried"
        + (counters.AverageSeconds is { } seconds ? $", {seconds:F0} s on average" : "")
        + "\nQuota used: " + (quotaUsedPercent is { } used ? $"{used:F0}% (reported by the provider)" : "unknown (the provider reports none)");

    /// <summary>
    /// What the agent's calls cost, said as cost. Empty when the provider has reported no usage, so nothing is shown for a fact
    /// nobody measured.
    /// </summary>
    public static string Tokens(int calls, long tokensUsed) => calls <= 0 && tokensUsed <= 0 ? ""
        : $"Calls: {calls:N0}, tokens reported by the provider: {tokensUsed:N0}."
          + " This is a cost figure, not a task count: it includes calls that were not tasks.";
}
