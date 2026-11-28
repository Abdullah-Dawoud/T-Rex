namespace Trex.Core.Sessions;

/// <summary>One agent that actually ran in a turn: its provider, tokens, time and number of runs.</summary>
/// <param name="Tokens">Input plus output tokens as the provider reported them; null when it reported none.</param>
public sealed record ExecutionSummaryRow(string Agent, string Provider, long? Tokens, double Seconds, int Runs);

/// <summary>
/// The table shown under a finished reply: only agents that ran, their tokens and time, a total, and the files changed.
/// Everything comes from the session's own records; nothing is estimated.
/// </summary>
public sealed record ExecutionSummary(IReadOnlyList<ExecutionSummaryRow> Rows, long? TotalTokens, double TotalSeconds, IReadOnlyList<string> Files, bool HasErrors)
{
    public static ExecutionSummary Build(Session session)
    {
        List<RunRecord> runs;
        List<FileChange> changes;
        List<Artifact> artifacts;
        lock (session)
        {
            runs = session.Runs.ToList();
            changes = session.Changes.ToList();
            artifacts = session.Artifacts.ToList();
        }
        var rows = runs.Where(run => run.Agent.Length > 0 || run.AgentId.Length > 0)
            .GroupBy(run => run.AgentId.Length > 0 ? run.AgentId : run.Agent, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var reported = group.Select(run => run.Usage).Where(usage => usage?.InputTokens is not null || usage?.OutputTokens is not null).ToList();
                var last = group.Last();
                var provider = group.Select(run => run.Provider.Length > 0 ? run.Provider : run.Model).LastOrDefault(value => value.Length > 0) ?? "";
                return new ExecutionSummaryRow(last.Agent.Length > 0 ? last.Agent : group.Key, provider,
                    reported.Count == 0 ? null : reported.Sum(usage => (usage!.InputTokens ?? 0) + (usage.OutputTokens ?? 0)),
                    group.Sum(run => Math.Max(0, run.Seconds)), group.Count());
            }).ToList();
        var anyTokens = rows.Any(row => row.Tokens is not null);
        var summed = rows.Sum(row => row.Seconds);
        var wall = session.Outcome?.Seconds ?? 0;
        var files = changes.Select(change => change.Path).Concat(artifacts.Select(artifact => artifact.Path))
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var failed = session.Status is SessionStatus.Failed or SessionStatus.StartFailed or SessionStatus.Partial or SessionStatus.Unverified or SessionStatus.Interrupted
            || session.Tasks.Any(task => task.State is TaskState.Failed or TaskState.Blocked or TaskState.RepairRequired)
            || runs.Any(run => run.Outcome.Length > 0 && !run.Outcome.Equals("Ok", StringComparison.OrdinalIgnoreCase));
        return new(rows, anyTokens ? rows.Sum(row => row.Tokens ?? 0) : null, wall > 0 ? wall : summed, files, failed);
    }
}
