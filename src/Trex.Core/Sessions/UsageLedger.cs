using Trex.Core.Agents;

namespace Trex.Core.Sessions;

/// <summary>Locally recorded request usage. Null token counts mean the agent did not report them.</summary>
public sealed record AgentUsageSnapshot(UsageReport? Current, UsageReport? Today, UsageReport? SevenDays,
    int RequestsToday, int RequestsSevenDays, int UnreportedRequestsSevenDays, string Provider, string Model);

public static partial class UsageLedger
{
    /// <summary>When a conversation was last used: its update time, or its creation time when that is later or missing.</summary>
    internal static DateTimeOffset LastActivity(DateTimeOffset created, DateTimeOffset updated) => updated > created ? updated : created;

    public static AgentUsageSnapshot For(SessionStore sessions, string agentId, string agentName, Session? current = null, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.Now;
        var today = at.LocalDateTime.Date;
        var week = at.AddDays(-7);
        UsageReport? todayUsage = null, weekUsage = null;
        var todayCount = 0;
        var weekCount = 0;
        var unknown = 0;
        var foundCurrent = false;
        var summaries = sessions.List();
        foreach (var summary in summaries)
        {
            // A conversation counts by when it was last used, not when it began, so a long-running one used today is not skipped.
            var lastUsed = LastActivity(summary.CreatedAt, summary.UpdatedAt);
            if (lastUsed < week || !summary.Agents.Contains(agentName, StringComparer.OrdinalIgnoreCase)
                && !summary.Usage.ContainsKey(agentId)) continue;
            if (current?.Id == summary.Id) foundCurrent = true;
            Count(lastUsed, summary.Usage.GetValueOrDefault(agentId));
        }
        if (current is not null && !foundCurrent) Count(LastActivity(current.CreatedAt, current.UpdatedAt), current.Usage.GetValueOrDefault(agentId));
        var latest = current?.Runs.LastOrDefault(run => run.AgentId.Equals(agentId, StringComparison.OrdinalIgnoreCase));
        return new(current?.Usage.GetValueOrDefault(agentId), todayUsage, weekUsage, todayCount, weekCount, unknown,
            latest?.Provider ?? "", latest?.Model ?? "");

        void Count(DateTimeOffset when, UsageReport? report)
        {
            if (when < week) return;
            weekCount++;
            weekUsage = UsageReport.Combine(weekUsage, report);
            if (report is null || report.InputTokens is null && report.OutputTokens is null) unknown++;
            if (when.LocalDateTime.Date != today) return;
            todayCount++;
            todayUsage = UsageReport.Combine(todayUsage, report);
        }
    }
}
