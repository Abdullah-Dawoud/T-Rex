namespace Trex.Core.Settings;

/// <summary>
/// Role an agent holds in the team. One agent holds at most one role. Leader and Backup Leader have at most one agent each;
/// Backup Worker is a prioritized list of any length.
/// </summary>
public enum AgentRole
{
    /// <summary>Normal worker: receives tasks by confidence, consumption and ability.</summary>
    Member,
    /// <summary>Primary Leader: plans, assigns and reviews.</summary>
    Leader,
    /// <summary>Works as a normal worker while the Leader is healthy and is promoted to Leader if the Leader genuinely fails.</summary>
    BackupLeader,
    /// <summary>Held in reserve. Replaces a failed worker on a compatible task. Never becomes Leader automatically.</summary>
    BackupWorker,
}

/// <summary>
/// Single place that changes role settings, so roles never contradict each other.
/// Confidence and consumption never activate a backup role.
/// </summary>
public static class OrchestrationRoles
{
    private static bool Same(string a, string b) => a.Length > 0 && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public static bool IsLeader(TrexSettings settings, string id) =>
        id.Length > 0 && !id.Equals("auto", StringComparison.OrdinalIgnoreCase) && Same(settings.Leader, id);

    public static bool IsBackup(TrexSettings settings, string id) => Same(settings.BackupAgent, id);
    public static bool IsBackupLeader(TrexSettings settings, string id) => IsBackup(settings, id);
    public static bool IsBackupWorker(TrexSettings settings, string id) => WorkerList(settings).Any(item => Same(item, id));

    /// <summary>The prioritized Backup Worker ids (first = tried first). Reads the legacy single value when the list is empty.</summary>
    public static IReadOnlyList<string> WorkerList(TrexSettings settings)
    {
        var list = new List<string>();
        var source = settings.BackupWorkers is { Count: > 0 } ? settings.BackupWorkers : [settings.BackupWorker ?? ""];
        foreach (var id in source)
            if (!string.IsNullOrWhiteSpace(id) && !list.Any(item => Same(item, id))) list.Add(id);
        return list;
    }

    private static void StoreWorkers(TrexSettings settings, IEnumerable<string> ids)
    {
        settings.BackupWorkers = ids.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.BackupWorker = settings.BackupWorkers.FirstOrDefault() ?? "";
    }

    public static AgentRole RoleOf(TrexSettings settings, string id) =>
        IsLeader(settings, id) ? AgentRole.Leader
        : IsBackupLeader(settings, id) ? AgentRole.BackupLeader
        : IsBackupWorker(settings, id) ? AgentRole.BackupWorker
        : AgentRole.Member;

    /// <summary>The Backup Leader the engine may promote: empty when turned off, unset or contradictory.</summary>
    public static string EffectiveBackup(TrexSettings settings) =>
        settings.BackupEnabled && settings.BackupAgent.Length > 0 && !IsLeader(settings, settings.BackupAgent)
            && !IsBackupWorker(settings, settings.BackupAgent) ? settings.BackupAgent : "";

    public static string EffectiveBackupLeader(TrexSettings settings) => EffectiveBackup(settings);

    /// <summary>The Backup Workers the engine may use as replacements, in priority order: empty when turned off; never the Leader or Backup Leader.</summary>
    public static IReadOnlyList<string> EffectiveBackupWorkers(TrexSettings settings) =>
        !settings.BackupWorkerEnabled ? [] : WorkerList(settings).Where(id => !IsLeader(settings, id) && !Same(id, settings.BackupAgent)).ToList();

    /// <summary>The first (highest priority) effective Backup Worker, or empty.</summary>
    public static string EffectiveBackupWorker(TrexSettings settings) => EffectiveBackupWorkers(settings).FirstOrDefault() ?? "";

    /// <summary>
    /// Gives <paramref name="id"/> exactly one role. Its previous role is cleared. A new Leader or Backup Leader replaces the previous
    /// holder (who becomes a normal worker); a Backup Worker is appended to the priority list. Returns false only for an empty agent id.
    /// </summary>
    public static bool SetRole(TrexSettings settings, string id, AgentRole role)
    {
        if (id.Length == 0) return false;
        if (IsLeader(settings, id) && role != AgentRole.Leader) settings.Leader = "auto";
        if (IsBackupLeader(settings, id) && role != AgentRole.BackupLeader) settings.BackupAgent = "";
        if (IsBackupWorker(settings, id) && role != AgentRole.BackupWorker) StoreWorkers(settings, WorkerList(settings).Where(item => !Same(item, id)));
        switch (role)
        {
            case AgentRole.Leader: settings.Leader = id; break;
            case AgentRole.BackupLeader: settings.BackupAgent = id; break;
            case AgentRole.BackupWorker:
                if (!IsBackupWorker(settings, id)) StoreWorkers(settings, WorkerList(settings).Append(id));
                break;
        }
        return true;
    }

    /// <summary>Makes <paramref name="id"/> the Leader. Any backup role it held is cleared.</summary>
    public static void SetLeader(TrexSettings settings, string id)
    {
        if (id.Length == 0 || id.Equals("auto", StringComparison.OrdinalIgnoreCase)) { settings.Leader = "auto"; return; }
        SetRole(settings, id, AgentRole.Leader);
    }

    public static void ClearLeader(TrexSettings settings) => settings.Leader = "auto";

    /// <summary>
    /// Makes <paramref name="id"/> the Backup Leader. Refused (false, nothing changes) when the agent is the pinned Leader:
    /// the Leader cannot back itself up.
    /// </summary>
    public static bool SetBackup(TrexSettings settings, string id)
    {
        if (IsLeader(settings, id)) return false;
        return SetRole(settings, id, AgentRole.BackupLeader);
    }

    public static bool SetBackupLeader(TrexSettings settings, string id) => SetBackup(settings, id);

    /// <summary>Makes <paramref name="id"/> the Backup Worker. Refused when the agent is the pinned Leader.</summary>
    public static bool SetBackupWorker(TrexSettings settings, string id)
    {
        if (IsLeader(settings, id)) return false;
        return SetRole(settings, id, AgentRole.BackupWorker);
    }

    public static void ClearBackup(TrexSettings settings) => settings.BackupAgent = "";
    public static void ClearBackupWorker(TrexSettings settings) => StoreWorkers(settings, []);

    /// <summary>Removes one agent from the Backup Worker list.</summary>
    public static void RemoveBackupWorker(TrexSettings settings, string id) => StoreWorkers(settings, WorkerList(settings).Where(item => !Same(item, id)));

    /// <summary>Adds the agent to the Backup Worker list, or removes it when it is already there. Refused (false) for the pinned Leader.</summary>
    public static bool ToggleBackupWorker(TrexSettings settings, string id)
    {
        if (id.Length == 0 || IsLeader(settings, id)) return false;
        if (IsBackupWorker(settings, id)) { RemoveBackupWorker(settings, id); return true; }
        return SetRole(settings, id, AgentRole.BackupWorker);
    }

    /// <summary>Moves a Backup Worker up (negative) or down (positive) in the fallback order.</summary>
    public static void MoveBackupWorker(TrexSettings settings, string id, int delta)
    {
        var list = WorkerList(settings).ToList();
        var index = list.FindIndex(item => Same(item, id));
        if (index < 0) return;
        var target = Math.Clamp(index + delta, 0, list.Count - 1);
        var moved = list[index];
        list.RemoveAt(index);
        list.Insert(target, moved);
        StoreWorkers(settings, list);
    }

    /// <summary>Repairs settings saved by older versions where roles name the same agent. Leader wins, then Backup Leader.</summary>
    public static bool Normalize(TrexSettings settings)
    {
        settings.Leader = string.IsNullOrWhiteSpace(settings.Leader) ? "auto" : settings.Leader;
        settings.BackupAgent ??= "";
        settings.BackupWorker ??= "";
        settings.BackupWorkers ??= [];
        var changed = false;
        if (settings.BackupAgent.Length > 0 && IsLeader(settings, settings.BackupAgent)) { settings.BackupAgent = ""; changed = true; }
        var before = string.Join('|', WorkerList(settings)) + "#" + settings.BackupWorker;
        StoreWorkers(settings, WorkerList(settings).Where(id => !IsLeader(settings, id) && !Same(id, settings.BackupAgent)));
        if (before != string.Join('|', settings.BackupWorkers) + "#" + settings.BackupWorker) changed = true;
        return changed;
    }
}
