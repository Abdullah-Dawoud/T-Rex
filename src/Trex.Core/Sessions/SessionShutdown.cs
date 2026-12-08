using System.Diagnostics;

namespace Trex.Core.Sessions;

/// <summary>
/// What closing T-Rex does with work in flight. Cancelling is not enough: the engine has to reach a terminal state and write its own
/// last session, and the store's background queue has to drain, before workspace state is saved and the process exits. Otherwise a
/// clean quit loses the last turns and the checkpoint, and the saved session reads as if it stopped earlier than it did.
/// </summary>
public static class SessionShutdown
{
    /// <summary>How long a closing app waits for running requests and their queued writes before it exits anyway.</summary>
    public static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Waits for the given run tasks (the front request and any parked ones), then for every queued session write, inside one budget.
    /// Returns true when both finished in time; false means something was still writing when the wait ran out.
    /// </summary>
    public static bool WaitForWrites(SessionStore store, IEnumerable<Task>? runs, TimeSpan? timeout = null)
    {
        var budget = timeout ?? Timeout;
        var clock = Stopwatch.StartNew();
        var finished = true;
        foreach (var run in runs ?? [])
        {
            if (run.IsCompleted) continue;
            var remaining = budget - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) { finished = false; break; }
            try { if (!run.Wait(remaining)) finished = false; }
            // A crashed run still saved whatever it could; the queue flush below is what has to land.
            catch (Exception ex) when (ex is AggregateException or ObjectDisposedException) { }
        }
        var left = budget - clock.Elapsed;
        var flushed = store.FlushForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        return finished && flushed;
    }
}
