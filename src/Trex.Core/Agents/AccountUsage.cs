using System.Text.Json;

namespace Trex.Core.Agents;

/// <summary>One usage window as the provider reports it (for example "5 hours": 12% used, resets at 14:30).</summary>
public sealed record UsageWindow(string Label, double UsedPercent, DateTimeOffset? ResetsAt);

/// <summary>Tokens counted over a time window (for example "Last 7 days": 1.2M).</summary>
public sealed record TokenWindow(string Label, long Tokens, TimeSpan Span);

/// <summary>How a quota window is named and how urgent it is, the same for every provider.</summary>
public static class UsageWindowText
{
    /// <summary>"5-hour" becomes "5-hour rolling window", "Weekly" becomes "Weekly limit", a model name stays as it is.</summary>
    public static string Describe(string label)
    {
        var text = label.Trim();
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+-hour$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return text + " rolling window";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^(1-day|daily|24-hour|day)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Daily limit";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^(weekly|7-day|week)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Weekly limit";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^(monthly|30-day|month)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Monthly quota";
        return text;
    }

    /// <summary>0 = fine, 1 = getting low (70% used), 2 = nearly out (90% used).</summary>
    public static int Level(double usedPercent) => usedPercent >= 90 ? 2 : usedPercent >= 70 ? 1 : 0;

    /// <summary>"resets in 2 h 10 min", "resets in 3 d 4 h", or "" when the provider gave no reset time.</summary>
    public static string ResetText(DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        if (resetsAt is not { } reset) return "";
        var left = reset - now;
        if (left <= TimeSpan.Zero) return "resetting now";
        if (left.TotalDays >= 1) return $"resets in {(int)left.TotalDays} d {left.Hours} h";
        if (left.TotalHours >= 1) return $"resets in {(int)left.TotalHours} h {left.Minutes} min";
        return $"resets in {Math.Max(1, left.Minutes)} min";
    }
}

/// <summary>Where usage numbers come from, from strongest to weakest evidence.</summary>
public enum UsageOrigin
{
    /// <summary>The provider reports account quota (percent used, reset time).</summary>
    ProviderQuota,
    /// <summary>The agent's own CLI reports token totals (for example 'opencode stats').</summary>
    ProviderTokens,
    /// <summary>T-Rex counted tokens from the agent's local session files on this computer.</summary>
    LocalTranscripts,
    /// <summary>Local model runtime: no account quota exists.</summary>
    LocalRuntime,
    None,
}

/// <summary>
/// Account usage or quota exactly as an agent reports it. T-Rex never estimates
/// quota: when an agent does not report it, <see cref="Reported"/> is false.
/// </summary>
public sealed record AccountUsage
{
    public bool Reported { get; init; }
    public string Plan { get; init; } = "";
    public IReadOnlyList<UsageWindow> Windows { get; init; } = [];
    /// <summary>Where the numbers come from (for example "codex app-server").</summary>
    public string Source { get; init; } = "";
    public string Message { get; init; } = "";
    public DateTimeOffset RefreshedAt { get; init; } = DateTimeOffset.UtcNow;
    public UsageOrigin Origin { get; init; } = UsageOrigin.None;
    /// <summary>Token totals when the source counts tokens instead of reporting quota.</summary>
    public IReadOnlyList<TokenWindow> TokenWindows { get; init; } = [];
    /// <summary>Cost the source reports for the longest token window, in USD.</summary>
    public decimal? CostUsd { get; init; }

    public static AccountUsage NotReported(string message = "Usage not reported by this agent.") => new() { Message = message };
}

/// <summary>Adapters whose agent reports account usage through a documented, quota-free call.</summary>
public interface IAccountUsageSource
{
    Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken);
}

public static class AccountUsageParser
{
    /// <summary>
    /// Parses the reply to Codex's app-server request "account/rateLimits/read".
    /// Only plan and usage windows are kept; account identifiers and e-mail are never read.
    /// </summary>
    public static AccountUsage FromCodex(JsonElement result)
    {
        var windows = new List<UsageWindow>();
        var plan = "";
        if (result.TryGetProperty("rateLimits", out var limits) && limits.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "primary", "secondary" })
            {
                if (!limits.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object) continue;
                if (!window.TryGetProperty("usedPercent", out var used) || used.ValueKind != JsonValueKind.Number) continue;
                var minutes = window.TryGetProperty("windowDurationMins", out var duration) && duration.ValueKind == JsonValueKind.Number ? duration.GetInt64() : 0;
                DateTimeOffset? resets = window.TryGetProperty("resetsAt", out var at) && at.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(at.GetInt64()) : null;
                windows.Add(new UsageWindow(WindowLabel(minutes, name), used.GetDouble(), resets));
            }
            if (limits.TryGetProperty("planType", out var type) && type.ValueKind == JsonValueKind.String) plan = type.GetString() ?? "";
        }
        return windows.Count == 0
            ? AccountUsage.NotReported("Codex did not report usage limits for this account.")
            : new AccountUsage { Reported = true, Plan = plan, Windows = windows, Source = "Codex (codex app-server, account/rateLimits/read)", Origin = UsageOrigin.ProviderQuota };
    }

    private static string WindowLabel(long minutes, string fallback) => minutes switch
    {
        <= 0 => fallback == "primary" ? "Short window" : "Long window",
        10080 => "Weekly",
        < 60 => $"{minutes}-minute",
        _ when minutes % 1440 == 0 => $"{minutes / 1440}-day",
        _ when minutes % 60 == 0 => $"{minutes / 60}-hour",
        _ => $"{minutes}-minute",
    };
}
