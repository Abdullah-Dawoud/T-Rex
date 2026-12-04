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
    public bool WriteInspectionRequired { get; set; }
    /// <summary>
    /// The user (or T-Rex's stall guard) stopped the call. Files on disk and the recorded evidence are the state to resume from;
    /// this never locks the conversation into read-only mode.
    /// </summary>
    public bool UserStopped { get; set; }

    /// <summary>
    /// Always false. A run that may have written files never locks the conversation: the next run (a resume, another model or agent, or a
    /// new message) is told that files may have changed and checks them first, as Codex and Claude Code do.
    /// <see cref="WriteInspectionRequired"/> is kept as history only.
    /// </summary>
    public bool BlocksWrites => false;
    public string NextAction { get; set; } = "";
}
