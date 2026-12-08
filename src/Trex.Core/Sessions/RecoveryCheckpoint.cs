namespace Trex.Core.Sessions;

/// <summary>Bounded operational recovery state. Not verified durable knowledge or permission to replay writes.</summary>
public sealed class RecoveryCheckpoint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string TaskId { get; set; } = "";
    public string Objective { get; set; } = "";
    public string FailedAgent { get; set; } = "";
    public string NextAgent { get; set; } = "";
    public string Availability { get; set; } = "Unknown";
    public string Reason { get; set; } = "";
    public string State { get; set; } = "Awaiting decision";
    public List<string> CompletedTasks { get; set; } = [];
    public List<string> RemainingTasks { get; set; } = [];
    public List<string> FileObservations { get; set; } = [];
    public List<string> Evidence { get; set; } = [];
    public string RequiredCapabilities { get; set; } = "";
    /// <summary>
    /// The tail of what the failed call itself had written (redacted and bounded by <see cref="RequestEngine.FailedAttemptLimit"/>), so the agent
    /// that continues it knows what that attempt did, not only which files exist. Marked when it was cut. Never a result: it is the words of a
    /// call that did not finish.
    /// </summary>
    public string FailedAttempt { get; set; } = "";
    public bool WriteInspectionRequired { get; set; }
    /// <summary>
    /// The user (or T-Rex's stall guard) stopped the call. Files on disk and the recorded evidence are the state to resume from;
    /// this never locks the conversation into read-only mode.
    /// </summary>
    public bool UserStopped { get; set; }

    /// <summary>
    /// <see cref="UserStopped"/> was decided from the run's outcome when this checkpoint was made. Checkpoints saved by earlier
    /// versions do not carry it, and only for those is the reason text still read.
    /// </summary>
    public bool StateRecorded { get; set; }

    /// <summary>True when this checkpoint should hold the conversation read-only until files are inspected.</summary>
    public bool BlocksWrites => WriteInspectionRequired && !UserStopped
        && (StateRecorded || !Reason.Contains("cancelled", StringComparison.OrdinalIgnoreCase) && !Reason.StartsWith("Stopped", StringComparison.Ordinal));
    public string NextAction { get; set; } = "";

    /// <summary>
    /// The task kept its place: the fallback chain ran out (or the user declined the switch), so this checkpoint is the state a
    /// continuation starts from instead of a fresh prompt.
    /// </summary>
    public bool Resumable { get; set; }

    /// <summary>
    /// The text the agent had already produced when the call stopped, redacted the same way the session stores it. A continuation
    /// is told to go on from it instead of starting over, so a half-written answer is never thrown away.
    /// </summary>
    public string PartialResponse { get; set; } = "";

    /// <summary>
    /// The agent the user declined to switch to. Kept so the same switch is offered again from Continue: declining once does not
    /// use up the option.
    /// </summary>
    public string DeclinedNextAgent { get; set; } = "";
}
