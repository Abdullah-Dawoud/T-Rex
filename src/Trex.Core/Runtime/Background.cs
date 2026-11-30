namespace Trex.Core.Runtime;

/// <summary>
/// The one way to start work that nobody awaits. Every failure is caught and written to the T-Rex log,
/// so a background task can never fail unobserved. Cancellation is not an error and is not logged.
/// </summary>
public static class Background
{
    /// <summary>The application log. Set once by <see cref="TrexCore"/>; tests and tools may leave it empty.</summary>
    public static TrexLog? Log { get; set; }

    public static void FireAndLog(Func<Task> work, string operation, TrexLog? log = null) => _ = RunAsync(work, operation, log);

    public static void FireAndLog(Action work, string operation, TrexLog? log = null) => _ = RunAsync(() => { work(); return Task.CompletedTask; }, operation, log);

    private static async Task RunAsync(Func<Task> work, string operation, TrexLog? log)
    {
        try { await Task.Run(work).ConfigureAwait(false); }
        catch (OperationCanceledException) { (log ?? Log)?.Write("background_cancelled", new { operation }); }
        catch (Exception ex) { (log ?? Log)?.Error("background_failed", ex, new { operation }); }
    }
}
