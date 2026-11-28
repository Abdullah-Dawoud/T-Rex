using System.Diagnostics;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

public enum TeamProbeState { Passed, Failed, NotRun, Cancelled }
public sealed record TeamProbeRequest(string Id, Func<CancellationToken, Task<McpProbeResult>> Probe);
public sealed record TeamProbeOutcome(string Id, TeamProbeState State, string Detail, McpProbeResult? Result = null);

/// <summary>Explicit reviewed handshake jobs only. No AI requests or tool calls are scheduled here.</summary>
public sealed class TeamProbeScheduler
{
    public async Task<IReadOnlyList<TeamProbeOutcome>> RunAsync(IReadOnlyList<TeamProbeRequest> requests, CancellationToken cancellationToken,
        TimeSpan? perProbe = null, TimeSpan? total = null)
    {
        if (requests.Count > 100 || requests.Select(request => request.Id).Distinct().Count() != requests.Count) throw new ArgumentException("Choose at most 100 distinct probes.");
        var individual = perProbe ?? TimeSpan.FromSeconds(10); var overall = total ?? TimeSpan.FromSeconds(30);
        if (individual <= TimeSpan.Zero || individual > TimeSpan.FromSeconds(10) || overall <= TimeSpan.Zero || overall > TimeSpan.FromSeconds(30)) throw new ArgumentException("Probe budget exceeds reviewed limits.");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); budget.CancelAfter(overall);
        var results = requests.Select(request => new TeamProbeOutcome(request.Id, TeamProbeState.NotRun, "Not scheduled within the team budget.")).ToArray();
        var next = -1;
        async Task Worker()
        {
            while (!budget.IsCancellationRequested)
            {
                var index = Interlocked.Increment(ref next); if (index >= requests.Count) break;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget.Token); timeout.CancelAfter(individual);
                var watch = Stopwatch.StartNew(); Task<McpProbeResult>? pending = null;
                try
                {
                    pending = requests[index].Probe(timeout.Token);
                    var result = await pending.WaitAsync(timeout.Token).ConfigureAwait(false);
                    results[index] = new(requests[index].Id, result.Ok ? TeamProbeState.Passed : TeamProbeState.Failed, result.Message, result);
                }
                catch (OperationCanceledException)
                {
                    results[index] = new(requests[index].Id, cancellationToken.IsCancellationRequested ? TeamProbeState.Cancelled : TeamProbeState.NotRun,
                        $"Check stopped after {watch.Elapsed.TotalSeconds:F1}s; process termination may still be pending.");
                    // An uncooperative operation retains this worker's slot; do not increase live concurrency.
                    if (pending is { IsCompleted: false }) { _ = pending.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted); return; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
                { results[index] = new(requests[index].Id, TeamProbeState.Failed, Redactor.Redact(ex.Message)); }
            }
        }
        await Task.WhenAll(Enumerable.Range(0, Math.Min(4, requests.Count)).Select(_ => Worker())).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
            for (var i = 0; i < results.Length; i++) if (results[i].State == TeamProbeState.NotRun) results[i] = results[i] with { State = TeamProbeState.Cancelled, Detail = "Cancelled; not checked." };
        return results;
    }
}
