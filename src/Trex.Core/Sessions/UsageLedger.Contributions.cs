using Trex.Core.Agents;

namespace Trex.Core.Sessions;

/// <summary>Provider values plus attributable observed work. Cached/reasoning tokens are subsets, never extra billed tokens.</summary>
public sealed record ModelContribution
{
    public string Agent { get; init; } = "";
    public string AgentId { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    public bool ModelReported { get; init; }
    public bool WorkAttributionPartial { get; init; }
    public bool AttributionOmitted { get; init; }
    public int Invocations { get; init; }
    public int UnreportedInvocations { get; init; }
    public UsageReport? Usage { get; init; }
    public double? Seconds { get; init; }
    public bool DurationPartial { get; init; }
    public int ToolCalls { get; init; }
    public int Errors { get; init; }
    public int Retries { get; init; }
    public int SkillsObserved { get; init; }
    public int SkillSupplyRecords { get; init; }
    public bool Synthetic { get; init; }
    public string[] Roles { get; init; } = [];
    public string[] Tasks { get; init; } = [];
    public string[] Files { get; init; } = [];
    public string[] Tests { get; init; } = [];
    public string[] SkillsSupplied { get; init; } = [];
    public string[] Outcomes { get; init; } = [];
    public string[] EvidenceSources { get; init; } = [];
    public long? ReportedTokens => Usage?.InputTokens is { } input && Usage.OutputTokens is { } output ? input + output : null;
    public string Coverage => Usage is null ? "Not reported" : UnreportedInvocations > 0 || Usage.IsPartialAggregate || Usage.InputTokens is null || Usage.OutputTokens is null ? "Partial provider report" : "Provider report";
}

public sealed record UsageContributionSnapshot
{
    public int Sessions { get; init; } = 1;
    public int SessionsWithoutAttribution { get; init; }
    public int OmittedRuns { get; init; }
    public long OmittedEvents { get; init; }
    public int Handoffs { get; init; }
    public bool CompactHistory { get; init; }
    public int OmittedModelEntries { get; init; }
    public List<ModelContribution> Models { get; init; } = [];
}

public static partial class UsageLedger
{
    /// <summary>RunRecord is the accounting owner. Nested provider telemetry is evidence, not an additional bill.</summary>
    public static UsageContributionSnapshot Contributions(Session session, string? taskId = null)
    {
        lock (session)
        {
            var events = session.Events.Where(item => taskId is null || item.TaskId == taskId).ToArray();
            var evidence = events.Where(item => item.RunId.Length > 0).ToLookup(item => item.RunId);
            var runs = session.Runs.Where(run => taskId is null || run.TaskId == taskId).SelectMany(ExpandCalls).ToList();
            // Older sessions have runtime envelopes but no run records. Only the last root envelope per run counts.
            if (session.Runs.Count == 0)
                foreach (var envelope in events.Where(item => item.Kind == RuntimeEventKind.UsageUpdated && item.RunId.Length > 0 && (item.ParentId.Length == 0 || item.ParentId == item.RunId))
                    .GroupBy(item => item.RunId).Select(group => group.Last()))
                    runs.Add(new() { RunId = envelope.RunId, Agent = envelope.Agent, Provider = envelope.Provider, Model = envelope.Model, TaskId = envelope.TaskId, Usage = envelope.Usage, Seconds = envelope.Seconds ?? 0 });
            // A running invocation has real start evidence, but may not yet have an accounting record.
            var known = runs.Where(run => run.RunId.Length > 0).Select(run => run.RunId).ToHashSet(StringComparer.Ordinal);
            foreach (var start in events.Where(item => item.Kind == RuntimeEventKind.AgentStarted && item.RunId.Length > 0).GroupBy(item => item.RunId).Select(group => group.First()))
            {
                if (known.Contains(start.RunId)) continue;
                if (events.Any(item => item.RunId == start.RunId && item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error && item.ParentId == start.RunId)) continue;
                // Legacy run records have no stable ID. Avoid counting their matching start twice.
                if (runs.Any(run => run.RunId.Length == 0 && run.Agent == start.Agent && run.TaskId == start.TaskId)) continue;
                runs.Add(new() { RunId = start.RunId, Agent = start.Agent, Provider = start.Provider, Model = start.Model, TaskId = start.TaskId, Purpose = start.Title, Outcome = "Running / completion not recorded" });
            }
            var models = runs.GroupBy(run => (run.Agent, run.AgentId, run.Provider, run.Model)).Select(group =>
            {
                UsageReport? usage = null; var unreported = 0;
                foreach (var run in group)
                {
                    if (run.Usage is null || run.Usage.InputTokens is null && run.Usage.OutputTokens is null) unreported++;
                    usage = UsageReport.Combine(usage, run.Usage);
                }
                if (usage is not null && (unreported > 0 || session.DroppedRuns > 0)) usage = usage with { IsPartialAggregate = true };
                var observed = group.Where(run => run.RunId.Length > 0).SelectMany(run => evidence[run.RunId])
                    .Where(item => item.Agent.Length == 0 || item.Agent == group.Key.Agent).ToArray();
                var durations = group.Where(run => run.Seconds > 0).ToArray();
                return new ModelContribution
                {
                    Agent = group.Key.Agent, AgentId = group.Key.AgentId, Provider = group.Key.Provider, Model = group.Key.Model,
                    ModelReported = group.All(run => run.ModelReported), WorkAttributionPartial = group.Any(run => run.AdapterCalls.Count > 0 && run.RunId.Length == 0),
                    Invocations = group.Count(), UnreportedInvocations = unreported, Usage = usage,
                    Seconds = durations.Length == 0 ? null : durations.Sum(run => run.Seconds), DurationPartial = durations.Length != group.Count(),
                    Roles = Distinct(group.Select(run => run.Purpose)), Tasks = Distinct(group.Select(run => run.TaskId)),
                    Files = Distinct(observed.Where(item => item.Kind == RuntimeEventKind.FileChanged && item.Path.Length > 0).Select(item => item.Path + " · " + RuntimeEvents.SourceLabel(item.Source))),
                    Tests = Distinct(observed.Where(item => item.Kind == RuntimeEventKind.TestCompleted).Select(item => item.Title + (item.ExitCode is { } code ? $" · exit {code}" : " · exit not reported") + " · " + RuntimeEvents.SourceLabel(item.Source))),
                    SkillsSupplied = Distinct(observed.Where(item => item.Kind == RuntimeEventKind.SkillUsed && item.Source == RuntimeEventSource.Trex).Select(item => item.Title)),
                    SkillSupplyRecords = observed.Count(item => item.Kind == RuntimeEventKind.SkillUsed && item.Source == RuntimeEventSource.Trex),
                    SkillsObserved = observed.Count(item => item.Kind == RuntimeEventKind.SkillUsed && item.Source is RuntimeEventSource.Agent or RuntimeEventSource.Provider),
                    ToolCalls = observed.Where(item => item.Kind is RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall)
                        .Select(item => (item.RunId, item.Agent, item.Source, Identity: item.NativeId.Length > 0 ? item.NativeId : item.Id)).Distinct().Count(),
                    Errors = group.Count(run => run.Outcome is "Failed" or "Unavailable" or "TimedOut" or "NoResult" or "AuthRequired" or "StartFailed") + observed.Count(item => item.Kind == RuntimeEventKind.Error && !item.ParentId.Equals(item.RunId, StringComparison.Ordinal)),
                    Retries = observed.Count(item => item.Kind == RuntimeEventKind.Retry), Synthetic = observed.Any(item => item.Source == RuntimeEventSource.Synthetic),
                    Outcomes = Distinct(group.Select(run => run.Outcome).Concat(observed.Where(item => item.Kind == RuntimeEventKind.TestCompleted && item.ExitCode == 0).Select(item => "Test exit 0: " + item.Title + " · " + RuntimeEvents.SourceLabel(item.Source)))),
                    EvidenceSources = Distinct(observed.Select(item => RuntimeEvents.SourceLabel(item.Source)).Concat(group.Where(run => run.Usage is not null).Select(run => "Usage: " + run.Usage!.Source))),
                };
            }).ToList();
            return new() { Models = models, SessionsWithoutAttribution = models.Count == 0 ? 1 : 0, OmittedRuns = session.DroppedRuns, OmittedEvents = session.DroppedEvents,
                Handoffs = session.RecoveryCheckpoints.Count(checkpoint => taskId is null || checkpoint.TaskId == taskId) };
        }
    }

    /// <summary>Only the explicitly selected project is eligible. Cross-project aggregation needs a separate authorized surface.</summary>
    public static UsageContributionSnapshot ProjectContributions(IEnumerable<SessionSummary> summaries, string project, string? team = null, DateTimeOffset? since = null)
    {
        var selected = summaries.Where(item => !item.Projectless && !string.IsNullOrWhiteSpace(project) && SessionStore.SamePath(item.Project, project)
            && (team is null || item.Team == team) && (since is null || item.CreatedAt >= since)).ToArray();
        var snapshots = selected.Select(item => item.Contributions).OfType<UsageContributionSnapshot>().ToArray();
        return new()
        {
            Sessions = selected.Length, SessionsWithoutAttribution = selected.Count(item => item.Contributions is null) + snapshots.Sum(item => item.SessionsWithoutAttribution),
            OmittedRuns = snapshots.Sum(item => item.OmittedRuns), OmittedEvents = snapshots.Sum(item => item.OmittedEvents), Handoffs = snapshots.Sum(item => item.Handoffs),
            CompactHistory = snapshots.Any(item => item.CompactHistory), OmittedModelEntries = snapshots.Sum(item => item.OmittedModelEntries),
            Models = snapshots.SelectMany(item => item.Models).GroupBy(row => (row.Agent, row.AgentId, row.Provider, row.Model, row.AttributionOmitted)).Select(group =>
            {
                UsageReport? usage = null; foreach (var row in group) usage = UsageReport.Combine(usage, row.Usage);
                var missing = group.Sum(row => row.UnreportedInvocations);
                if (usage is not null && missing > 0) usage = usage with { IsPartialAggregate = true };
                return new ModelContribution
                {
                    Agent = group.Key.Agent, AgentId = group.Key.AgentId, Provider = group.Key.Provider, Model = group.Key.Model,
                    ModelReported = group.All(row => row.ModelReported), WorkAttributionPartial = group.Any(row => row.WorkAttributionPartial),
                    AttributionOmitted = group.Any(row => row.AttributionOmitted), SkillSupplyRecords = group.Sum(row => row.SkillSupplyRecords),
                    Invocations = group.Sum(row => row.Invocations), UnreportedInvocations = missing, Usage = usage,
                    Seconds = group.All(row => row.Seconds is null) ? null : group.Sum(row => row.Seconds ?? 0), DurationPartial = group.Any(row => row.Seconds is null || row.DurationPartial),
                    ToolCalls = group.Sum(row => row.ToolCalls), Errors = group.Sum(row => row.Errors), Retries = group.Sum(row => row.Retries), SkillsObserved = group.Sum(row => row.SkillsObserved), Synthetic = group.Any(row => row.Synthetic),
                    Roles = Distinct(group.SelectMany(row => row.Roles)), Tasks = Distinct(group.SelectMany(row => row.Tasks)), Files = Distinct(group.SelectMany(row => row.Files)), Tests = Distinct(group.SelectMany(row => row.Tests)),
                    SkillsSupplied = Distinct(group.SelectMany(row => row.SkillsSupplied)), Outcomes = Distinct(group.SelectMany(row => row.Outcomes)), EvidenceSources = Distinct(group.SelectMany(row => row.EvidenceSources)),
                };
            }).ToList(),
        };
    }

    private static string[] Distinct(IEnumerable<string> values) => values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).Take(40).ToArray();

    /// <summary>Compact index projection. Overflow preserves exact numeric counters without inventing model attribution.</summary>
    public static UsageContributionSnapshot IndexContributions(Session session)
    {
        var snapshot = Contributions(session);
        var kept = new List<ModelContribution>(); var overflow = new List<ModelContribution>();
        foreach (var row in snapshot.Models)
        {
            if (kept.Count >= 63 || new[] { row.Agent, row.AgentId, row.Provider, row.Model }.Any(value => value.Length > 512)) { overflow.Add(row); continue; }
            kept.Add(Compact(row));
        }
        if (overflow.Count > 0)
        {
            UsageReport? usage = null; foreach (var row in overflow) usage = UsageReport.Combine(usage, row.Usage);
            var missing = overflow.Sum(row => row.UnreportedInvocations);
            if (usage is not null && missing > 0) usage = usage with { IsPartialAggregate = true };
            kept.Add(Compact(new ModelContribution
            {
                Agent = "Additional retained models", AttributionOmitted = true, WorkAttributionPartial = true,
                Invocations = overflow.Sum(row => row.Invocations), UnreportedInvocations = missing, Usage = usage,
                Seconds = overflow.All(row => row.Seconds is null) ? null : overflow.Sum(row => row.Seconds ?? 0), DurationPartial = overflow.Any(row => row.DurationPartial || row.Seconds is null),
                ToolCalls = overflow.Sum(row => row.ToolCalls), Errors = overflow.Sum(row => row.Errors), Retries = overflow.Sum(row => row.Retries),
                SkillSupplyRecords = overflow.Sum(row => row.SkillSupplyRecords), SkillsObserved = overflow.Sum(row => row.SkillsObserved), Synthetic = overflow.Any(row => row.Synthetic),
            }));
        }
        return snapshot with { Models = kept, CompactHistory = true, OmittedModelEntries = overflow.Count };

        static ModelContribution Compact(ModelContribution row) => row with
        {
            Roles = [], Tasks = [], Files = [], Tests = [], SkillsSupplied = [], Outcomes = [], EvidenceSources = [],
            Usage = row.Usage is null ? null : row.Usage with { Source = row.Usage.Source.Length > 200 ? row.Usage.Source[..200] : row.Usage.Source, RawMetadata = new Dictionary<string, string>() },
        };
    }

    private static IEnumerable<RunRecord> ExpandCalls(RunRecord run)
    {
        if (run.AdapterCalls.Count == 0) { yield return run; yield break; }
        // Compare the model each call is counted under: a call that reported none counts under the run's model. When
        // every call lands on the same model there is no routing change, so the run keeps its file, tool and test evidence.
        var sameModel = run.AdapterCalls.Select(call => call.ReportedModel.Length > 0 ? call.ReportedModel : run.Model).Distinct(StringComparer.Ordinal).Count() == 1;
        for (var index = 0; index < run.AdapterCalls.Count; index++)
        {
            var call = run.AdapterCalls[index];
            yield return new RunRecord
            {
                Agent = run.Agent, AgentId = run.AgentId, Provider = run.Provider,
                Model = call.ReportedModel.Length > 0 ? call.ReportedModel : run.Model,
                ModelReported = call.ReportedModel.Length > 0, TaskId = run.TaskId, Purpose = run.Purpose,
                Usage = call.Usage, Seconds = call.Seconds ?? 0, Outcome = call.Outcome,
                // Shared invocation evidence cannot be assigned to a particular provider model when routing changed.
                RunId = sameModel && index == 0 ? run.RunId : "", AdapterCalls = sameModel ? [] : [call],
            };
        }
    }
}
