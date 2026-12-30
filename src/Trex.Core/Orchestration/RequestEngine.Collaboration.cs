using Trex.Core.Agents;
using Trex.Core.Memory;
using Trex.Core.Projects;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Connections;

namespace Trex.Core.Orchestration;

/// <summary>A persisted dispatch reservation. An interrupted reservation never proves completion or authorizes replay.</summary>
public sealed class InvocationCheckpoint
{
    public string Id { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string State { get; set; } = "Reserved";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string Outcome { get; set; } = "";
    public double ActiveSeconds { get; set; }
    public int PromptCharacters { get; set; }
    public int EstimatedPromptTokens { get; set; }
    public int EstimatedProviderOverheadTokens { get; set; }
    public long? ReportedInputTokens { get; set; }
    public double ContextPreparationMilliseconds { get; set; }
}

public sealed partial class RequestEngine
{
    /// <summary>Balanced routing spreads execution tasks evenly across eligible agents.</summary>
    private bool UsesTaskShares => _options.Routing == RoutingPreset.Balanced;

    private bool UserNamedExecutor(string id)
    {
        var member = _options.Members.FirstOrDefault(candidate => candidate.Id == id);
        if (member is null) return false;
        foreach (var name in new[] { member.Name, member.Id }.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var actor = @"(?<![\p{L}\p{N}_-])" + System.Text.RegularExpressions.Regex.Escape(name) + @"(?![\p{L}\p{N}_-])";
            var assignment = @"(?:\b(?:assign|delegate|give)\b[^.;\r\n]{0,100}\bto\s+|\b(?:let|have|ask)\s+)" + actor
                + "|" + actor + @"\s*(?::(?!\s*\d+\s*%)|\b(?:should|must|will|handles?|owns?)\b)";
            if (System.Text.RegularExpressions.Regex.IsMatch(_options.Request, assignment,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))) return true;
        }
        return false;
    }

    /// <summary>
    /// The Backup Worker is held in reserve. It never receives planned work through shares, confidence or
    /// capability routing; it only takes over a failed worker's task. The Backup Leader is not reserved:
    /// it works as a normal worker until it is promoted.
    /// </summary>
    internal bool IsReservedBackup(TeamMember member) => IsBackupWorker(member) && !member.Id.Equals(_leader.Id, StringComparison.OrdinalIgnoreCase);

    internal bool IsBackupWorker(TeamMember member) => BackupWorkerRank(member) < int.MaxValue;

    /// <summary>Position in the Backup Worker fallback list (0 = tried first); int.MaxValue when the agent is not a Backup Worker.</summary>
    internal int BackupWorkerRank(TeamMember member)
    {
        var list = _options.BackupWorkers.Count > 0 ? _options.BackupWorkers : _options.BackupWorker.Length > 0 ? [_options.BackupWorker] : (IReadOnlyList<string>)[];
        for (var index = 0; index < list.Count; index++)
            if (member.Id.Equals(list[index], StringComparison.OrdinalIgnoreCase)) return index;
        return int.MaxValue;
    }

    internal bool IsBackupLeader(TeamMember member) =>
        _options.BackupAgent.Length > 0 && member.Id.Equals(_options.BackupAgent, StringComparison.OrdinalIgnoreCase);

    /// <summary>True once the Backup Leader has been promoted after a Leader failure.</summary>
    public bool BackupActivated { get; private set; }

    /// <summary>True once the Backup Worker has replaced a failed or promoted worker.</summary>
    public bool BackupWorkerActivated { get; private set; }

    private int ConfidenceOf(TeamMember member) => Math.Clamp(_options.Confidence.GetValueOrDefault(member.Id, RoutingScale.DefaultConfidence), RoutingScale.Minimum, RoutingScale.Maximum);

    private int ConsumptionLimitOf(TeamMember member) => Math.Clamp(_options.Consumption.GetValueOrDefault(member.Id, RoutingScale.DefaultConsumption), RoutingScale.Minimum, RoutingScale.Maximum);

    /// <summary>The agent as the router sees it: the user's two percentages and the provider-reported usage (unknown when none is reported).</summary>
    internal RoutingCandidate RoutingOf(TeamMember member, int load = 0) =>
        new(member.Id, ConfidenceOf(member), ConsumptionLimitOf(member), _options.Ledger?.QuotaUsedPercent(member.Id), load);

    /// <summary>True when the provider reports the agent used up the quota the user allowed. An agent that reports nothing is never exhausted.</summary>
    internal bool ConsumptionExhausted(TeamMember member) => RoutingOf(member).Exhausted;

    /// <summary>The tier the planning model gave the task, or the engine's own estimate when it gave none.</summary>
    internal static DifficultyTier TierOf(PlannedTask task, string role) => task.Difficulty ?? ConfidenceTiers.FromScore(TaskDifficulty(task, role));

    /// <summary>Remaining quota in steps of 10 so even spreading still decides between agents that are close.</summary>
    private double RemainingStep(TeamMember member) => Math.Floor((RoutingOf(member).RemainingPercent ?? ConsumptionLimitOf(member)) / 10d);

    /// <summary>0 (routine) to 1 (hard or critical), from what the task asks for and what it touches.</summary>
    internal static double TaskDifficulty(PlannedTask task, string role)
    {
        var text = (task.Title + " " + task.Objective).ToLowerInvariant();
        var score = 0.25 + Math.Min(0.2, task.Objective.Length / 2000d) + Math.Min(0.15, task.AffectedFiles.Count * 0.03) + Math.Min(0.1, task.Dependencies.Count * 0.04);
        // Whole words only: "trace" is not "race", "checklist" is not "list". A trailing * marks a stem ("migrat*" also matches "migration").
        string[] hard = ["architect*", "design*", "security", "auth", "authentication", "authorization", "migrat*", "concurren*", "race", "algorithm*", "refactor*", "debug*", "root cause", "critical", "payment*", "performance", "complex*"];
        string[] routine = ["rename*", "format", "formatting", "typo*", "comment", "comments", "document", "documentation", "list", "lists", "summar*", "boilerplate", "simple", "lint*", "readme"];
        score += Math.Min(0.3, hard.Count(word => HasWord(text, word)) * 0.1);
        score -= Math.Min(0.2, routine.Count(word => HasWord(text, word)) * 0.1);
        if (role is "reviewer" or "planner") score += 0.1;
        return Math.Clamp(score, 0, 1);
    }

    private static bool HasWord(string text, string word) => System.Text.RegularExpressions.Regex.IsMatch(text,
        @"\b" + System.Text.RegularExpressions.Regex.Escape(word.TrimEnd('*')).Replace(@"\ ", @"\s+") + (word.EndsWith('*') ? @"\w*\b" : @"\b"),
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));


    /// <summary>
    /// The agent for a task the leader left to T-Rex, or null with <paramref name="unassignable"/> saying why every agent was ruled out.
    /// A task no agent can take is reported, never handed to an agent the filters rejected. This is the only implementation of task
    /// routing. Agents with a configuration problem, no spendable consumption left, a reserved backup role or no access to the session's
    /// context are left out first. The rest are ordered: healthy agents first; the agent whose role fits the task; for a review or test,
    /// an agent that did not do the work it checks; the nearest confidence tier (hard work to high confidence, filler to low confidence,
    /// which keeps strong agents free, see <see cref="TaskRouter.TierDistance"/>); the most remaining consumption in steps of ten percent
    /// (an unknown quota counts as its full limit); then an agent that can read the project. When work is distributed across healthy
    /// agents, role fit, tier and remaining consumption come first and the agent with the fewest tasks so far breaks ties.
    /// </summary>
    private TeamMember? SelectTaskMember(PlannedTask task, string role, LeaderPlan plan, out string? unassignable, bool distribute = false)
    {
        unassignable = null;
        var dependencyAgents = Tasks().Where(item => task.Dependencies.Contains(item.Id))
            .Select(item => item.Agent)
            .Concat(plan.Tasks.Where(item => task.Dependencies.Contains(item.Id)).Select(item => item.Agent))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tier = TierOf(task, role);
        var candidates = Team.Where(member => ConfigurationFailure(member) is null
            && !ConsumptionExhausted(member)
            && !IsReservedBackup(member)
            && CanReceiveSessionContext(member) && (!IsPinnedDestination(_leader) || member.Id == _leader.Id)
            && (task.AffectedFiles.Count == 0 || member.CanWrite)).ToList();
        if (_options.ProductionTools is not null && TaskProductionTools(task.AffectedFiles, task.Objective).Any())
            candidates = candidates.Where(ProductionTools.CanRun).ToList();
        if (distribute)
        {
            var eligible = candidates.Where(member => _registry.Health(member.Id).Healthy ).ToArray();
            var counts = Tasks().Where(item => item.CountsTowardTaskShare && item.State is not (TaskState.Skipped or TaskState.Cancelled))
                .GroupBy(item => item.Agent).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
            if (eligible.Length > 0)
                return eligible.OrderByDescending(member => member.Adapter.FollowsPlanningProtocol)
                    .ThenByDescending(member => task.AffectedFiles.Count == 0 || RoleFit(member, role, _options.AllowCommands))
                    .ThenBy(member => TaskRouter.TierDistance(RoutingOf(member), tier))
                    .ThenByDescending(member => RemainingStep(member))
                    .ThenBy(member => counts.GetValueOrDefault(member.Id))
                    .ThenByDescending(member => member.Id == task.Agent)
                    .First();
        }
        return candidates.OrderByDescending(member => _registry.Health(member.Id).Healthy)
            .ThenByDescending(member => member.Adapter.FollowsPlanningProtocol)
            .ThenByDescending(member => RoleFit(member, role, _options.AllowCommands))
            .ThenByDescending(member => (role is "reviewer" or "tester") && !dependencyAgents.Contains(member.Id))
            .ThenBy(member => TaskRouter.TierDistance(RoutingOf(member), tier))
            .ThenByDescending(member => RemainingStep(member))
            .ThenByDescending(member => member.CanReadFiles)
            .FirstOrDefault() is { } chosen ? chosen : Unassignable(task, out unassignable);
    }

    private TeamMember? Unassignable(PlannedTask task, out string? reason)
    {
        var needsTools = _options.ProductionTools is not null && TaskProductionTools(task.AffectedFiles, task.Objective).Any();
        reason = string.Join("; ", _options.Members.Select(member => member.Name + ": " + (
            ConfigurationFailure(member) is { } failure ? failure.Reason
            : ConsumptionExhausted(member) ? "used up the consumption you allowed"
            : IsReservedBackup(member) ? "reserved as a backup"
            : !CanReceiveSessionContext(member) ? "may not receive this conversation's context"
            : IsPinnedDestination(_leader) && member.Id != _leader.Id ? "the request is pinned to " + _leader.Name
            : task.AffectedFiles.Count > 0 && !member.CanWrite ? "cannot change files (read-only)"
            : needsTools && !ProductionTools.CanRun(member) ? "cannot run the production tool this task needs"
            : "not eligible"))) + ".";
        return null;
    }

    private static IEnumerable<ProductionTool> TaskProductionTools(IEnumerable<string> outputs, string objective) =>
        outputs.Select(ProductionTools.ForOutput).OfType<ProductionTool>()
            .Concat(ProductionTools.Catalog.Where(tool => ProductionTools.ExplicitlyRequests(objective, tool))).DistinctBy(tool => tool.Id);

    internal static bool RoleFit(TeamMember member, string role, bool allowCommands) => role.ToLowerInvariant() switch
    {
        "planner" => member.Adapter.Capabilities.Contains(Capability.Planning),
        "reviewer" => member.Adapter.Capabilities.Contains(Capability.CodeReview),
        "tester" => allowCommands && member.Adapter.Capabilities.Contains(Capability.Testing)
            && member.Adapter.Capabilities.Contains(Capability.RunCommands),
        _ => member.CanWrite,
    };

    private void RecordExecutionDecision(bool isolatedText = false)
    {
        lock (Session)
        {
            Session.ExecutionBudget ??= _options.Budget;
            Session.ExecutionDecision = CollaborationExecution.Decide(Intent, Session.Tasks, _options.MaxParallel, isolatedText);
        }
        // Kept in the record for the technical view. It is T-Rex's own reasoning about scheduling, not news for the person who asked.
        Save();
    }

    internal static int EstimatePromptTokens(TeamMember member, string prompt)
    {
        var extraBytes = System.Text.Encoding.UTF8.GetByteCount(prompt) - prompt.Length;
        return (int)Math.Ceiling(prompt.Length / member.Adapter.CharsPerToken + extraBytes);
    }

    private static int ProviderOverhead(TeamMember member) => member.Adapter.PromptOverheadTokens;

    private static long AvailableInputTokens(TeamMember member)
    {
        var window = member.ContextWindow ?? member.ReportedContextWindow;
        if (window is not > 0) return long.MaxValue;
        var output = Math.Clamp(member.ReportedMaxOutputTokens ?? window.Value / 4, 1, Math.Max(1, window.Value / 2));
        return window.Value - output - ProviderOverhead(member);
    }

    private static bool FitsContext(TeamMember member, string prompt) =>
        EstimatePromptTokens(member, prompt) <= AvailableInputTokens(member);

    private string CheckRequestBudget()
    {
        lock (Session) return RequestBudgetProblem(Session.ExecutionBudget ??= _options.Budget);
    }

    /// <summary>
    /// The tokens an agent really worked through. An agent rereads the same conversation on every step, and that part comes from the provider's
    /// cache; Codex counts it inside its input, Claude Code and Antigravity beside it. Counting it as new stopped a long job after two tasks:
    /// 1.1 of the 1.2 million tokens Codex reported had been read from the cache.
    /// </summary>
    internal static double NewTokens(UsageReport usage)
    {
        double input = Math.Max(0, usage.InputTokens ?? 0), cached = Math.Max(0, usage.CachedInputTokens ?? 0);
        return (cached <= input ? input - cached : input) + Math.Max(0, usage.OutputTokens ?? 0);
    }

    // Caller holds the session lock. The reservation repeats this check after context preparation.
    private string RequestBudgetProblem(CollaborationBudget budget)
    {
        if (Session.BudgetExceededReason.Length > 0) return Session.BudgetExceededReason;
        string problem;
        if (ExecutionRemaining <= TimeSpan.Zero) problem = "Request elapsed-time budget exhausted.";
        else if (Math.Max(Session.Dispatches.Count, Session.Runs.Count + Session.DroppedRuns) >= budget.MaximumInvocations) problem = "Request agent-invocation budget exhausted.";
        else if (Session.BudgetToolEvents >= budget.MaximumToolEvents) problem = "Observed tool-event budget exhausted.";
        else if (Session.ReservedPromptCharacters >= budget.MaximumTotalPromptCharacters) problem = "Cumulative request prompt budget exhausted. Reduce inputs before retrying.";
        else if (Session.Usage.Values.Sum(NewTokens) >= budget.MaximumObservedTokens)
            problem = "Reported token budget exhausted. Unreported usage cannot be measured.";
        else return "";
        return Session.BudgetExceededReason = problem;
    }

    private static AgentRunResult BlockedDispatch(string reason, RunOutcome outcome = RunOutcome.Failed) =>
        new() { Outcome = outcome, Reason = reason, DispatchBudgetBlocked = true };

    private InvocationCheckpoint? ReserveDispatch(TeamMember member, string prompt, string purpose, string taskId, double preparationMs,
        out string problem, out bool budgetBlocked)
    {
        lock (Session)
        {
            var budget = Session.ExecutionBudget ??= _options.Budget;
            problem = RequestBudgetProblem(budget);
            budgetBlocked = problem.Length > 0;
            if (budgetBlocked) return null;
            if (prompt.Length > budget.MaximumPromptCharacters || !FitsContext(member, prompt))
            {
                problem = "Core instructions and evidence exceed this agent's estimated context budget. Reduce inputs or choose a larger context window.";
                if (prompt.Length > budget.MaximumPromptCharacters)
                {
                    budgetBlocked = true;
                    Session.BudgetExceededReason = problem;
                }
                return null;
            }
            if (prompt.Length > budget.MaximumTotalPromptCharacters - Session.ReservedPromptCharacters)
            {
                budgetBlocked = true;
                problem = Session.BudgetExceededReason = "Cumulative request prompt budget exhausted. Reduce inputs before retrying.";
                return null;
            }
            var task = Session.Tasks.FirstOrDefault(item => item.Id == taskId);
            var key = task is null ? $"{Session.Id}/call/{Session.Dispatches.Count + 1}"
                : $"{Session.Id}/{task.Id}/{task.Attempts}/{member.Id}/{purpose}";
            if (Session.Dispatches.Any(item => item.Id == key))
            {
                problem = "This task attempt was already dispatched. Inspect its saved evidence before explicit recovery; it was not replayed.";
                return null;
            }
            var checkpoint = new InvocationCheckpoint { Id = key, AgentId = member.Id, TaskId = taskId, Purpose = purpose, StartedAt = DateTimeOffset.UtcNow,
                PromptCharacters = prompt.Length, EstimatedPromptTokens = EstimatePromptTokens(member, prompt),
                EstimatedProviderOverheadTokens = ProviderOverhead(member), ContextPreparationMilliseconds = preparationMs };
            Session.Dispatches.Add(checkpoint);
            Session.ReservedPromptCharacters += prompt.Length;
            return checkpoint;
        }
    }

    private void PrepareTaskContract(TaskItem task, TeamMember member)
    {
        lock (Session)
        {
            task.Contract = new()
            {
                Id = Session.Id + "/" + task.Id,
                Objective = task.Objective,
                AssignedAgent = member.Id,
                Capabilities = member.Adapter.Capabilities.Select(capability => "Declared: " + capability).ToList(),
                InputTaskIds = task.Dependencies.ToList(),
                InputArtifacts = Session.Artifacts.Where(artifact => task.Dependencies.Contains(artifact.TaskId)).Select(artifact => artifact.Path).Distinct().ToList(),
                OwnedPaths = task.AffectedFiles.ToList(),
                AllowedTools = UsesTools(member).Select(tool => tool.Name)
                    .Concat(_servers.Where(server => SkillFor(server.SkillId, member)).Select(server => server.Name))
                    .Concat(task.NeedsWrite && member.CanWrite && member.CanReadFiles && member.Adapter.Capabilities.Contains(Capability.RunCommands)
                        ? (_options.ProductionTools ?? []).Where(tool => tool.Executable is not null).Select(tool => tool.Tool.Name) : [])
                    .Distinct().ToList(),
                AcceptanceCriteria = new[] { "Requested objective (requires assessment): " + task.Objective }
                    .Concat(task.AffectedFiles.Select(path => "Check declared output within project: " + path)).ToList(),
                Deadline = _options.AgentTimeout == Timeout.InfiniteTimeSpan ? null : DateTimeOffset.UtcNow + _options.AgentTimeout,
                Attempt = task.Attempts,
                InputFingerprints = task.Contract is { } previous && previous.Attempt == task.Attempts
                    ? previous.InputFingerprints : [],
                State = task.State.ToString(),
            };
        }
        Save();
    }

    private static StringComparer ProjectPathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private IEnumerable<string> HandoffFiles(TaskItem task) => Tasks()
        .Where(prior => prior.State == TaskState.Done && task.Dependencies.Contains(prior.Id))
        .SelectMany(prior => prior.AffectedFiles.Concat(prior.Contract?.OutputArtifacts ?? []))
        .Where(path => path.IndexOfAny(['*', '?']) < 0 && ProjectScanner.IsInside(_options.Project, path))
        .Select(path => Path.GetRelativePath(_options.Project, Path.Combine(_options.Project, path)))
        .Distinct(ProjectPathComparer).Take(64);

    // Preserve byte identity for small artifacts. Large media uses filesystem metadata
    // to avoid reading gigabytes from the UI or scheduling thread.
    private string FileFingerprint(string relative)
    {
        if (!ProjectScanner.IsInside(_options.Project, relative)) return "";
        try
        {
            var path = Path.Combine(_options.Project, relative);
            var file = new FileInfo(path);
            if (!file.Exists) return Directory.Exists(path) ? "" : "missing";
            MemorySelectedFiles.DemandRegular(path);
            var length = file.Length;
            var modified = file.LastWriteTimeUtc;
            if (length > 8 * 1024 * 1024) return $"metadata:{length}:{modified.Ticks}";
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            file.Refresh();
            return file.Exists && file.Length == length && file.LastWriteTimeUtc == modified ? "sha256:" + hash : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    private Dictionary<string, string> SnapshotHandoffInputs(TaskItem task)
    {
        var result = new Dictionary<string, string>(ProjectPathComparer);
        if (!_options.Permissions.ReadFiles) return result;
        foreach (var relative in HandoffFiles(task))
        {
            if (task.AffectedFiles.Any(output => PathsOverlap(output, relative))) continue;
            var stamp = FileFingerprint(relative);
            if (stamp.Length > 0) result[relative] = stamp;
        }
        return result;
    }

    private string? StaleHandoffInput(TaskItem task, IReadOnlyDictionary<string, string> inputs)
    {
        var selected = HandoffFiles(task).ToHashSet(ProjectPathComparer);
        foreach (var prior in Tasks().Where(prior => prior.State == TaskState.Done && task.Dependencies.Contains(prior.Id)))
        foreach (var (path, expected) in prior.Contract?.OutputFingerprints ?? [])
        {
            if (task.AffectedFiles.Any(output => PathsOverlap(output, path))) continue;
            if (inputs.TryGetValue(path, out var observed) && observed != expected && !WrittenSince(_options.Project, Tasks(), path, prior))
                return path + " changed after the dependency was completed.";
            if (!inputs.ContainsKey(path) && selected.Contains(path))
                return path + " could not be checked against the completed dependency.";
        }
        return null;
    }

    private string? ChangedHandoffInput(TaskItem task, IReadOnlyDictionary<string, string> inputs)
    {
        foreach (var (path, stamp) in inputs)
            if (stamp != FileFingerprint(path) && !WrittenSince(_options.Project, Tasks(), path, task))
                return path + " changed after the task received it. Review the current file before retrying.";
        return null;
    }

    /// <summary>
    /// Whether this request's own work explains a file that is not as <paramref name="after"/> left it: a task that may write has worked since.
    /// Later steps are there to build on earlier ones, so that is no conflict; a file somebody else changed meanwhile is.
    /// </summary>
    internal static bool WrittenSince(string project, IEnumerable<TaskItem> tasks, string path, TaskItem after) => after.Ended is { } ended && tasks.Any(task =>
        task.Id != after.Id && task.NeedsWrite && task.Started is { } started && (task.Ended is not { } done || done > ended)
        && (started >= ended || task.AffectedFiles.Any(output => PathsOverlap(project, output, path))));

    /// <summary>
    /// What changed under a task while it worked. Its own edits are its work, declared or not; only a file it was given that another task
    /// wrote at the same time, or that changed under a task that writes nothing, means it may have read something old.
    /// </summary>
    private string? ConflictingHandoffInput(TaskItem task, Dictionary<string, string> inputs, bool wrote)
    {
        foreach (var path in inputs.Keys.ToList())
        {
            var now = FileFingerprint(path);
            if (inputs[path] == now) continue;
            var others = Tasks().Where(other => other.Id != task.Id && other.NeedsWrite && other.Started is not null
                && (other.Ended is not { } ended || ended > task.Started) && other.AffectedFiles.Any(output => PathsOverlap(output, path)));
            if (!wrote || others.Any()) return path + " changed after the task received it. Review the current file before retrying.";
            lock (Session) inputs[path] = now;
        }
        return null;
    }

    private void SealTaskOutputs(TaskItem task)
    {
        if (!_options.Permissions.ReadFiles || task.Contract is not { } contract) return;
        foreach (var path in task.AffectedFiles.Concat(contract.OutputArtifacts)
            .Where(path => path.IndexOfAny(['*', '?']) < 0 && ProjectScanner.IsInside(_options.Project, path))
            .Select(path => Path.GetRelativePath(_options.Project, Path.Combine(_options.Project, path)))
            .Distinct(ProjectPathComparer).Take(64))
        {
            var stamp = FileFingerprint(path);
            if (stamp.Length > 0) contract.OutputFingerprints[path] = stamp;
        }
    }
}
