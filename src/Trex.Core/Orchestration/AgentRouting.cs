using System.Collections.Concurrent;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>The only values a confidence or consumption slider can take: 10 to 100 in steps of 10.</summary>
public static class RoutingScale
{
    public const int Minimum = 10;
    public const int Maximum = 100;
    public const int Step = 10;
    public const int DefaultConfidence = 50;
    public const int DefaultConsumption = 100;

    public static IReadOnlyList<int> Values { get; } = Enumerable.Range(1, 10).Select(index => index * Step).ToArray();

    public static bool IsValid(int value) => value is >= Minimum and <= Maximum && value % Step == 0;

    /// <summary>Throws for a value the slider cannot produce, so a bad value is never stored silently.</summary>
    public static int Require(int value, string name) =>
        IsValid(value) ? value : throw new ArgumentOutOfRangeException(name, value, $"{name} must be {Minimum} to {Maximum} in steps of {Step}.");

    /// <summary>Moves a stored value (for example an old 1 to 100 setting) to the nearest valid step. Used only when reading old data.</summary>
    public static int Snap(int value) => Math.Clamp((int)Math.Round(value / (double)Step, MidpointRounding.AwayFromZero) * Step, Minimum, Maximum);
}

/// <summary>How hard a task is, or how hard a task an agent is trusted with. Order matters: it is the distance used for routing.</summary>
public enum DifficultyTier { Filler, Routine, Moderate, Hard }

public static class ConfidenceTiers
{
    /// <summary>Above 70: hard and complex. 50 to 70: moderately complex. 25 to under 50: routine and simple. Under 25: very simple, repetitive, parallel filler.</summary>
    public static DifficultyTier Of(int confidence) => confidence > 70 ? DifficultyTier.Hard : confidence >= 50 ? DifficultyTier.Moderate : confidence >= 25 ? DifficultyTier.Routine : DifficultyTier.Filler;

    public static string Describe(DifficultyTier tier) => tier switch
    {
        DifficultyTier.Hard => "hard and complex tasks",
        DifficultyTier.Moderate => "moderately complex tasks",
        DifficultyTier.Routine => "routine, simple tasks",
        _ => "very simple, repetitive and parallel filler tasks",
    };

    /// <summary>The planning model states a difficulty word per task. Anything it does not state is left to the caller.</summary>
    public static DifficultyTier? Parse(string? word) => (word ?? "").Trim().ToLowerInvariant() switch
    {
        "hard" or "complex" or "critical" => DifficultyTier.Hard,
        "moderate" or "medium" => DifficultyTier.Moderate,
        "routine" or "simple" or "easy" => DifficultyTier.Routine,
        "trivial" or "filler" or "repetitive" => DifficultyTier.Filler,
        _ => null,
    };

    /// <summary>Maps the 0 to 1 difficulty estimate used when the planner did not state one.</summary>
    public static DifficultyTier FromScore(double score) => score > 0.7 ? DifficultyTier.Hard : score >= 0.5 ? DifficultyTier.Moderate : score >= 0.25 ? DifficultyTier.Routine : DifficultyTier.Filler;
}

public enum RoutingSource { Global, Project }

/// <summary>A per-project override of an agent's two percentages. Null keeps the global value.</summary>
public sealed class AgentRoutingOverride
{
    private int? _confidence;
    private int? _consumption;
    public int? Confidence { get => _confidence; set => _confidence = value is null ? null : RoutingScale.Snap(value.Value); }
    public int? Consumption { get => _consumption; set => _consumption = value is null ? null : RoutingScale.Snap(value.Value); }
}

/// <summary>An agent's two user-editable percentages after the project override is applied, and which one won.</summary>
public sealed record ResolvedRouting(int Confidence, RoutingSource ConfidenceSource, int Consumption, RoutingSource ConsumptionSource)
{
    public string Explain => $"Confidence {Confidence}% ({(ConfidenceSource == RoutingSource.Project ? "this project's setting wins over the global one" : "global setting")}); "
        + $"consumption {Consumption}% ({(ConsumptionSource == RoutingSource.Project ? "this project's setting wins over the global one" : "global setting")}).";
}

public static class RoutingResolver
{
    /// <summary>The project's value wins when it has one; otherwise the global value applies.</summary>
    public static ResolvedRouting Resolve(TrexSettings settings, ProjectProfile? project, string agentId)
    {
        var global = settings.AgentOptions.GetValueOrDefault(agentId);
        var local = project?.AgentRouting.GetValueOrDefault(agentId);
        return new(local?.Confidence ?? global?.Confidence ?? RoutingScale.DefaultConfidence, local?.Confidence is null ? RoutingSource.Global : RoutingSource.Project,
            local?.Consumption ?? global?.Consumption ?? RoutingScale.DefaultConsumption, local?.Consumption is null ? RoutingSource.Global : RoutingSource.Project);
    }
}

/// <summary>Counters and the measured success rate of one agent. Every number comes from an event that happened.</summary>
public sealed class AgentCounters
{
    public int Assigned { get; set; }
    public int Completed { get; set; }
    public int Failed { get; set; }
    public int Retried { get; set; }
    public double TotalSeconds { get; set; }
    /// <summary>
    /// Every invocation of this agent, task or not. A call that was not a task is a call and not an assignment: counting it as a task
    /// would invent work, and not counting it at all left tokens on an agent with no recorded run.
    /// </summary>
    public int Calls { get; set; }
    /// <summary>Tokens the agent reported using. Zero until a provider reports some.</summary>
    public long TokensUsed { get; set; }

    public int Finished => Completed + Failed;
    /// <summary>Seconds per finished task, or null before one finished.</summary>
    public double? AverageSeconds => Finished == 0 ? null : TotalSeconds / Finished;
    /// <summary>Share of finished tasks that completed, or null before one finished. It is shown beside the user's confidence and never replaces it.</summary>
    public double? SuccessRate => Finished == 0 ? null : (double)Completed / Finished;

    public AgentCounters Copy() => (AgentCounters)MemberwiseClone();
}

/// <summary>
/// The measured side of routing: counters from real task events and the last quota the provider reported.
/// It never estimates quota. An agent whose provider reports none has an unknown value, not a made-up one.
/// </summary>
public sealed class AgentLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentCounters> _counters = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<UsageWindow>> _quotaUsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;

    public AgentLedger(string? path = null)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, AgentCounters>>(EarlierNames.Upgrade(File.ReadAllText(path)));
            if (loaded is not null) foreach (var (id, counters) in loaded) _counters[id] = counters;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private AgentCounters Of(string id) => _counters.TryGetValue(id, out var counters) ? counters : _counters[id] = new();

    public AgentCounters Counters(string agentId) { lock (_gate) return Of(agentId).Copy(); }

    public void Assigned(string agentId, bool retry)
    {
        lock (_gate) { var counters = Of(agentId); if (retry) counters.Retried++; else counters.Assigned++; }
        Save();
    }

    public void Finished(string agentId, bool success, double seconds)
    {
        lock (_gate)
        {
            var counters = Of(agentId);
            if (success) counters.Completed++; else counters.Failed++;
            counters.TotalSeconds += Math.Max(0, seconds);
        }
        Save();
    }

    /// <summary>
    /// Records one invocation of the agent and whatever usage the provider reported for it, in one place, so the call and its cost
    /// cannot be recorded separately and drift apart. A call with no reported usage still counts as a call.
    /// </summary>
    public void Called(string agentId, UsageReport? usage)
    {
        var tokens = (usage?.InputTokens ?? 0) + (usage?.OutputTokens ?? 0);
        lock (_gate)
        {
            var counters = Of(agentId);
            counters.Calls++;
            counters.TokensUsed += Math.Max(0, tokens);
        }
        Save();
    }

    /// <summary>Records the highest used percentage among the quota windows the provider reported. Anything else clears the value to unknown.</summary>
    public void SetQuota(string agentId, AccountUsage? usage)
    {
        if (usage is { Reported: true, Origin: UsageOrigin.ProviderQuota } && usage.Windows.Count > 0)
            _quotaUsed[agentId] = usage.Windows.ToList();
        else _quotaUsed.TryRemove(agentId, out _);
    }

    /// <summary>
    /// The provider-reported share of the quota already used, or null when the provider reports none. A window whose reset time has
    /// passed counts as fresh again: an agent held back as used up would otherwise get no run that could read the new figure, and stayed
    /// "used up" until the app restarted.
    /// </summary>
    public double? QuotaUsedPercent(string agentId)
    {
        if (!_quotaUsed.TryGetValue(agentId, out var windows)) return null;
        var now = DateTimeOffset.UtcNow;
        var current = windows.Where(window => window.ResetsAt is not { } reset || reset > now).ToList();
        return current.Count == 0 ? 0 : Math.Clamp(current.Max(window => window.UsedPercent), 0, 100);
    }

    /// <summary>One save at a time, so the newest counters are always the ones on disk.</summary>
    private readonly object _saveGate = new();

    /// <summary>
    /// Writes the counters. Saves are serialized, and the snapshot is taken inside the save, so a slower save can never overwrite a newer one.
    /// Each save uses its own temporary file, so two processes sharing the ledger never collide on it either.
    /// </summary>
    private void Save()
    {
        if (_path is null) return;
        lock (_saveGate)
        {
            var temporary = _path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                string json;
                lock (_gate) json = JsonSerializer.Serialize(_counters);
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(temporary, json);
                File.Move(temporary, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

/// <summary>An agent as the router sees it: the user's two numbers plus what was measured.</summary>
public sealed record RoutingCandidate(string Id, int Confidence, int ConsumptionLimit, double? QuotaUsedPercent, int Load = 0)
{
    /// <summary>Percent of the provider's quota T-Rex may still spend, or null when the provider reports no usage (unknown, never guessed).</summary>
    public double? RemainingPercent => QuotaUsedPercent is null ? null : Math.Max(0, ConsumptionLimit - QuotaUsedPercent.Value);

    /// <summary>The spendable quota is used up. Never true for an unknown value.</summary>
    public bool Exhausted => RemainingPercent is <= 0;

    public DifficultyTier Tier => ConfidenceTiers.Of(Confidence);
}

/// <summary>
/// The tier measure the engine's task assignment uses. The ordering itself lives in one place,
/// RequestEngine.SelectTaskMember (RequestEngine.Collaboration.cs), which documents it.
/// </summary>
public static class TaskRouter
{
    /// <summary>How far the agent's tier is from the task's tier. 0 is a match.</summary>
    public static int TierDistance(RoutingCandidate candidate, DifficultyTier task) => Math.Abs((int)candidate.Tier - (int)task);
}

/// <summary>
/// The order in which work moves on when an agent fails, is unavailable or has used up its consumption:
/// the Backup Leader takes over a failed Leader; a failed worker goes to the Backup Workers in their listed order,
/// then to the Backup Leader, then to any other member. A Backup Worker never takes over the Leader role.
/// </summary>
public static class FallbackChain
{
    public const string Order = "Leader, then Backup Leader, then Backup Worker, then Member";

    /// <summary>Lower goes first.</summary>
    public static int Key(bool leaderFailed, bool isBackupLeader, int backupWorkerRank) =>
        leaderFailed ? isBackupLeader ? 0 : 1
        : backupWorkerRank != int.MaxValue ? backupWorkerRank : isBackupLeader ? 1_000 : 10_000;
}
