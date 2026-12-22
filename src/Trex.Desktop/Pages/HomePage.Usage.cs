using Trex.Core.Agents;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    /// <summary>Usage lives on each agent card. The roster signature includes usage, so only real changes redraw cards.</summary>
    private void RefreshUsageStrip() => RefreshAgentRosterSoon();

    private AgentUsageSummary SummaryFor(string id) =>
        AgentUsageSummary.Build(id, Workspace.AccountUsage.GetValueOrDefault(id), Workspace.Session?.Runs ?? []);

    /// <summary>
    /// Text in the middle of the ring: percent used when a limit is known, a token count when only tokens are
    /// reported, "L" for local models, and "–" when nothing is reported.
    /// </summary>
    internal static string RingText(AgentUsageSummary summary) => summary switch
    {
        { UsedFraction: { } used } => Math.Round(used * 100).ToString("0"),
        { WeeklyTokens: { } tokens } => LocalUsageReaders.Compact(tokens),
        { Evidence: UsageEvidence.LocalRuntime } => "L",
        _ => "–",
    };
}
