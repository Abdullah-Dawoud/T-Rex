using Trex.Core.Sessions;

namespace Trex.Core.Agents;

/// <summary>
/// Where a usage number comes from. Never invented: T-Rex shows provider quota, provider token totals,
/// locally counted transcript tokens, or per-run tokens, and labels which one it is.
/// </summary>
public enum UsageEvidence
{
    /// <summary>Provider-reported account quota (percent used, reset time).</summary>
    Reported,
    /// <summary>Only per-run tokens reported to T-Rex in this conversation.</summary>
    SessionReported,
    Unavailable,
    /// <summary>Token totals reported by the agent's own CLI (for example 'opencode stats').</summary>
    ProviderTokens,
    /// <summary>Tokens T-Rex counted from the agent's local transcripts on this computer.</summary>
    LocalTokens,
    /// <summary>Local model runtime without any quota.</summary>
    LocalRuntime,
}

public sealed record ModelUsageRow(string Model, int Runs, long? InputTokens, long? OutputTokens, decimal? CostUsd, bool Complete);

/// <summary>What the Home dashboard shows for one agent.</summary>
public sealed record AgentUsageSummary(string AgentId, UsageEvidence Evidence, double? UsedFraction, string Plan,
    IReadOnlyList<UsageWindow> Windows, IReadOnlyList<ModelUsageRow> Models, string Note, DateTimeOffset? RefreshedAt)
{
    public IReadOnlyList<TokenWindow> TokenWindows { get; init; } = [];
    public string Source { get; init; } = "";
    public decimal? CostUsd { get; init; }

    /// <summary>Tokens in the 7-day window when the source counts tokens.</summary>
    public long? WeeklyTokens => TokenWindows.LastOrDefault(window => window.Span >= TimeSpan.FromDays(7))?.Tokens;

    /// <summary>Soonest reset among the provider's quota windows.</summary>
    public DateTimeOffset? NextReset => Windows.Where(window => window.ResetsAt is not null).Select(window => window.ResetsAt).Min();

    /// <summary>The most-used window decides the ring; the account limit nearest to running out matters most.</summary>
    public static AgentUsageSummary Build(string agentId, AccountUsage? account, IEnumerable<RunRecord> runs)
    {
        var rows = runs.Where(run => run.AgentId.Equals(agentId, StringComparison.OrdinalIgnoreCase) && run.Model.Length > 0)
            .GroupBy(run => run.Model, StringComparer.Ordinal)
            .Select(group =>
            {
                var usages = group.Select(run => run.Usage).ToList();
                long? Sum(Func<UsageReport, long?> pick) => usages.Any(usage => usage is not null && pick(usage) is not null)
                    ? usages.Where(usage => usage is not null).Sum(usage => pick(usage!) ?? 0) : null;
                decimal? cost = usages.Any(usage => usage?.CostUsd is not null) ? usages.Sum(usage => usage?.CostUsd ?? 0) : null;
                return new ModelUsageRow(group.Key, group.Count(), Sum(usage => usage.InputTokens), Sum(usage => usage.OutputTokens), cost,
                    usages.All(usage => usage is { InputTokens: not null, OutputTokens: not null, IsPartialAggregate: false }));
            }).OrderByDescending(row => row.Runs).ToList();
        if (account is { Reported: true, Windows.Count: > 0 })
            return new(agentId, UsageEvidence.Reported, Math.Clamp(account.Windows.Max(window => window.UsedPercent) / 100d, 0, 1), account.Plan,
                account.Windows, rows, account.Source, account.RefreshedAt) { Source = account.Source };
        if (account is { Origin: UsageOrigin.ProviderTokens or UsageOrigin.LocalTranscripts, TokenWindows.Count: > 0 })
        {
            return new(agentId, account.Origin == UsageOrigin.ProviderTokens ? UsageEvidence.ProviderTokens : UsageEvidence.LocalTokens, null, account.Plan,
                [], rows, account.Message, account.RefreshedAt)
            { TokenWindows = account.TokenWindows, Source = account.Source, CostUsd = account.CostUsd };
        }
        if (account is { Origin: UsageOrigin.LocalRuntime })
            return new(agentId, UsageEvidence.LocalRuntime, null, account.Plan, [], rows, account.Message, account.RefreshedAt) { Source = account.Source };
        var reported = rows.Any(row => row.InputTokens is not null || row.OutputTokens is not null);
        return new(agentId, reported ? UsageEvidence.SessionReported : UsageEvidence.Unavailable, null, "", [], rows,
            account?.Message is { Length: > 0 } message ? message : "This provider does not report account limits. Nothing is estimated.", account?.RefreshedAt);
    }

    /// <summary>One-line tooltip: used, remaining, limit, reset and where the numbers come from.</summary>
    public string Tooltip(string agentName)
    {
        var lines = new List<string> { agentName };
        switch (Evidence)
        {
            case UsageEvidence.Reported:
                foreach (var window in Windows)
                {
                    var reset = window.ResetsAt is { } at ? $", resets {at.ToLocalTime():ddd HH:mm}" : "";
                    lines.Add($"{window.Label}: {window.UsedPercent:0}% used, {Math.Max(0, 100 - window.UsedPercent):0}% left{reset}");
                }
                if (Plan.Length > 0) lines.Add("Plan: " + Plan);
                lines.Add("Source: provider-reported quota");
                break;
            case UsageEvidence.ProviderTokens or UsageEvidence.LocalTokens:
                foreach (var window in TokenWindows) lines.Add($"{window.Label}: {LocalUsageReaders.Compact(window.Tokens)} tokens");
                lines.Add("No account limit reported, so no percentage is shown.");
                if (Plan.Length > 0) lines.Add("Plan: " + Plan);
                lines.Add(Evidence == UsageEvidence.ProviderTokens ? "Source: token totals reported by the agent" : "Source: counted locally from the agent's transcripts (not a provider quota)");
                break;
            case UsageEvidence.LocalRuntime:
                lines.Add("Local model: no quota or usage limit.");
                break;
            case UsageEvidence.SessionReported:
                lines.Add("Tokens reported per run in this conversation; no account limit reported.");
                break;
            default:
                lines.Add(Note.Length > 0 ? Note : "Usage not reported.");
                break;
        }
        return string.Join("\n", lines);
    }
}
