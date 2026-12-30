using Trex.Core.Agents;

namespace Trex.Core.Sessions;

public enum SessionStatus
{
    Running, WaitingForInput, WaitingForApproval, Paused,
    /// <summary>The person pressed stop and the request has not confirmed yet. It is still in flight, and the screen says so.</summary>
    Stopping,
    Complete, CompleteWithFallback, Partial, Failed, StartFailed, Unverified, Cancelled,
    /// <summary>T-Rex stopped (crash, power loss, or the app was closed) while the session was running.</summary>
    Interrupted,
    OutputReadyReviewIncomplete,
    ExecutionReview,
}

public static class SessionStatusText
{
    public static bool IsActive(SessionStatus status) => status is SessionStatus.Running or SessionStatus.WaitingForInput or SessionStatus.WaitingForApproval or SessionStatus.Paused or SessionStatus.Stopping;
    public static bool IsSuccessful(SessionStatus status) => status is SessionStatus.Complete or SessionStatus.CompleteWithFallback or SessionStatus.OutputReadyReviewIncomplete;

    /// <summary>
    /// A request that finished with nothing outstanding. A failed review keeps its saved outputs, which is why <see cref="IsSuccessful"/>
    /// stays true for it, but it is not clean: the review that guards the work did not pass, and a green line or a zero exit code would tell
    /// a person and a script the opposite.
    /// </summary>
    public static bool IsClean(SessionStatus status) => status is SessionStatus.Complete or SessionStatus.CompleteWithFallback;

    /// <summary>How the finishing line is recorded: a clean finish, a warning for a stop, an interruption or a review that did not pass, or a failure.</summary>
    public static TimelineKind CompletionKind(SessionStatus status) => IsClean(status) ? TimelineKind.Done
        : status is SessionStatus.Cancelled or SessionStatus.Interrupted or SessionStatus.OutputReadyReviewIncomplete ? TimelineKind.Warning
        : TimelineKind.Failed;

    /// <summary>
    /// The exit code of a finished request. A review that did not pass has its own value (4) so a pipeline can tell it from a crash (1)
    /// and from a stop (130), and it is never 0.
    /// </summary>
    public static int ExitCode(SessionStatus status) => status switch
    {
        _ when IsClean(status) => 0,
        SessionStatus.OutputReadyReviewIncomplete => 4,
        SessionStatus.Cancelled => 130,
        SessionStatus.Partial or SessionStatus.Unverified => 3,
        _ => 1,
    };

    /// <summary>
    /// The name of a state in the user's words. A finished request whose review did not complete names which review outcome happened,
    /// so a failed review is never shown as the same thing as an optional review that was skipped.
    /// </summary>
    /// <summary>
    /// Whether an ending still owes the person a next step. It answers that question about one status rather than naming a set of states to
    /// keep in step, because the two hand-written lists this replaces drifted apart: the engine offered options the desktop never showed.
    /// </summary>
    public static bool NeedsNextStep(SessionStatus status) => status is SessionStatus.Failed or SessionStatus.StartFailed
        or SessionStatus.Partial or SessionStatus.Unverified or SessionStatus.Cancelled or SessionStatus.OutputReadyReviewIncomplete
        or SessionStatus.Interrupted;

    public static string Label(SessionStatus status, bool productionReady = false, string reviewStatus = "", bool declined = false) => declined && status == SessionStatus.Cancelled ? RunOutcomeWords.Declined : status switch
    {
        SessionStatus.Running => "Running",
        SessionStatus.WaitingForInput => "Needs your answer",
        SessionStatus.WaitingForApproval => "Needs your approval",
        SessionStatus.Paused => "Paused",
        SessionStatus.Stopping => "Stopping. Waiting for the agent to confirm.",
        SessionStatus.Complete => RunOutcomeWords.Completed,
        SessionStatus.CompleteWithFallback => RunOutcomeWords.Completed + " after a retry",
        SessionStatus.Partial => RunOutcomeWords.Incomplete,
        SessionStatus.Failed => RunOutcomeWords.Failed,
        // One word for the run, from the four in RunOutcomeWords; the reason, where there is one, follows a separator.
        SessionStatus.StartFailed => RunOutcomeWords.Failed + " · could not start",
        SessionStatus.Unverified => RunOutcomeWords.Completed + " · not checked",
        // Only a run the person stopped says this. Nothing else may claim they did something they did not do.
        SessionStatus.Cancelled => RunOutcomeWords.StoppedByYou,
        // One name for the state. "Incomplete · interrupted" put a prefix in front of the name, and "Completed · needs a review" did the
        // same: the tester read "Completed" and "Incomplete" as the state and could not tell they described the same kind of outcome.
        SessionStatus.Interrupted => "Interrupted",
        SessionStatus.ExecutionReview => "Needs a review",
        // One status word for a delivered result, and the review outcome said once, as detail (finding 218). The four
        // sentences this used to produce were one concept wearing four labels, in two cases and two separators.
        // One name for the state, everywhere it is drawn: a delivered result whose review did not pass is "Needs a review". The
        // detail (which review outcome it was) belongs in the line beside it, not in a second name for the same state. The tester read
        // "Needs a review", "Completed · Review failed", "Finished · Review failed" and "Request could not start" on one screen.
        SessionStatus.OutputReadyReviewIncomplete => "Needs a review",
        _ => status.ToString(),
    };

    /// <summary>
    /// Which review outcome a delivered result had, as the detail beside the status word. The same words are used on
    /// every surface, so "review failed" cannot be said one way in a list and another in the activity screen.
    /// </summary>
    public static string ReviewDetail(string reviewStatus) => reviewStatus switch
    {
        "Review Not Recorded" or "Review Off" => "Review not recorded",
        // Left as it is: every run that ends here is failing for a real reason (a permission refusal in the review step),
        // and the state is telling the truth. It stops appearing when that bug is fixed, not by being renamed.
        "Review Failed" => "Review failed",
        "Review Skipped" => "Review skipped",
        // The agent that did the work checked it. The work continues, but nothing here may read as an independent review.
        "SelfChecked" or "Self-certified review" => "Checked by the agent itself",
        _ => "Review incomplete",
    };

    /// <summary>
    /// The lines a finished request prints: the status, what happened, and the steps the user can take. A missing headline prints the code
    /// alone instead of a bare dash, and every recovery option prints in the order the engine ranked it, so a terminal is never left with a
    /// problem and no next step.
    /// </summary>
    public static IReadOnlyList<string> ResultLines(SessionStatus status, Outcome? outcome)
    {
        var headline = outcome?.Headline ?? "";
        var lines = new List<string> { headline.Length > 0 ? $"RESULT: {Code(status)} - {headline}" : $"RESULT: {Code(status)}" };
        if (outcome is null) return lines;
        if (outcome.Reason.Length > 0) lines.Add(outcome.Reason);
        if (outcome.Verification.Length > 0) lines.Add("Checked: " + outcome.Verification);
        lines.AddRange(outcome.WhatHappened.Select(line => "- " + line));
        if (outcome.PrimaryFailure.Length > 0) lines.Add("Problem: " + outcome.PrimaryFailure);
        lines.AddRange(outcome.Recovery.Select(option => option.Detail.Length > 0 ? $"Next: {option.Label} - {option.Detail}" : "Next: " + option.Label));
        return lines;
    }

    public static string Code(SessionStatus status) => status switch
    {
        SessionStatus.CompleteWithFallback => "COMPLETE_WITH_FALLBACK",
        SessionStatus.StartFailed => "START_FAILED",
        SessionStatus.WaitingForInput => "WAITING_FOR_INPUT",
        SessionStatus.WaitingForApproval => "WAITING_FOR_APPROVAL",
        SessionStatus.OutputReadyReviewIncomplete => "OUTPUT_READY_REVIEW_INCOMPLETE",
        _ => status.ToString().ToUpperInvariant(),
    };
}

public enum MessageType { Assignment, Question, Answer, Result, Review, Revision, Status, ToolEvent, System }

/// <summary>
/// One explicit message between participants (User, T-Rex, agents). Built only
/// from what an agent actually returned or what T-Rex actually did; never from
/// hidden model reasoning.
/// </summary>
public sealed class AgentMessage
{
    public long Seq { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public MessageType Type { get; set; }
    public string Text { get; set; } = "";
    public string TaskId { get; set; } = "";
}

public enum TimelineKind { Info, Start, Done, Failed, Fallback, Input, Approval, Warning }

public sealed class TimelineEntry
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public TimelineKind Kind { get; set; }
    public string Text { get; set; } = "";
    public string TaskId { get; set; } = "";
}

public enum TaskState { Queued, Waiting, Starting, Running, Verifying, Done, RepairRequired, Failed, Cancelled, Skipped, Blocked }

public sealed class TaskItem
{
    public Trex.Core.Orchestration.DelegatedTaskContract? Contract { get; set; }
    public string Id { get; set; } = "";
    /// <summary>Id the leader used, kept so later plans can refer to it.</summary>
    public string OriginalId { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    public string Title { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Agent { get; set; } = "";
    public TaskState State { get; set; } = TaskState.Queued;
    public bool QueuedAtInterruption { get; set; }
    public bool OptionalReview { get; set; }
    public string DepartmentRole { get; set; } = "";
    public List<string> Dependencies { get; set; } = [];
    public List<string> AffectedFiles { get; set; } = [];
    public List<string> RepairFor { get; set; } = [];
    public string Result { get; set; } = "";
    public string Error { get; set; } = "";
    public string Note { get; set; } = "";
    public string Verification { get; set; } = "";
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? Ended { get; set; }
    public int Attempts { get; set; }
    public UsageReport? Usage { get; set; }
    public bool NeedsWrite => AffectedFiles.Count > 0;
    public bool CountsTowardTaskShare { get; set; }
    /// <summary>Plan phase the leader grouped this task under; empty means "Tasks".</summary>
    public string Phase { get; set; } = "";
    /// <summary>What the task is expected to deliver, as planned before it ran.</summary>
    public string ExpectedOutput { get; set; } = "";
    /// <summary>Capability ids the planning model chose for this task (validated). Empty when it chose none.</summary>
    public List<string> Capabilities { get; set; } = [];
    /// <summary>The model's reason for that choice, recorded as it gave it.</summary>
    public string CapabilityReason { get; set; } = "";
    /// <summary>Why the task is Blocked: permission, dependency, tool or provider. Empty when not blocked.</summary>
    public string BlockKind { get; set; } = "";
    /// <summary>Prerequisite task ids that stopped this task from running.</summary>
    public List<string> BlockedBy { get; set; } = [];
    /// <summary>What the user can do to continue a blocked or failed task.</summary>
    public string Remedy { get; set; } = "";
    /// <summary>Per-artifact verification results recorded when the task finished.</summary>
    public List<string> ArtifactChecks { get; set; } = [];
    public string Label => Title.Length > 0 ? Title : Id;
}

/// <summary>Details of one agent run, shown under Diagnostics ("what ran").</summary>
public sealed class RunRecord
{
    public string? ProcessOutcome { get; set; }
    public string? HostTermination { get; set; }
    public string? ProviderFailureCode { get; set; }
    public AgentAvailabilityState? ProviderAvailability { get; set; }
    public bool StreamsIncomplete { get; set; }
    public bool SideEffectsPossible { get; set; }
    public Guid? NativeConversationId { get; set; }
    public string? NativeConversationModel { get; set; }
    public string FailureStage { get; set; } = "";
    public string Diagnostics { get; set; } = "";
    public bool ModelReported { get; set; }
    public List<AdapterCallUsage> AdapterCalls { get; set; } = [];
    /// <summary>Stable invocation identity shared with runtime evidence. Empty in older sessions.</summary>
    public string RunId { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Agent { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string Model { get; set; } = "";
    public string Provider { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string CommandLine { get; set; } = "";
    public int Pid { get; set; }
    public int? ExitCode { get; set; }
    public string Outcome { get; set; } = "";
    public string Reason { get; set; } = "";
    public double Seconds { get; set; }
    public UsageReport? Usage { get; set; }
}

public enum ArtifactKind { File, Report, Patch, Snapshot }

public sealed class Artifact
{
    public DateTime? ModifiedUtc { get; set; }
    public bool Intermediate { get; set; }
    public string ProducingAgent { get; set; } = "";
    public int? Attempt { get; set; }
    public string Verification { get; set; } = "";
    public List<ArtifactRevision> Revisions { get; set; } = [];
    public string MediaType { get; set; } = "";
    public string PreviewPath { get; set; } = "";
    public string PreviewSha256 { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long? Bytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public double? DurationSeconds { get; set; }
    public string Operation { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public ArtifactKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Absolute path (files inside the project, reports inside the T-Rex data folder).</summary>
    public string Path { get; set; } = "";
    public string Detail { get; set; } = "";
    public string TaskId { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FileChange
{
    public string Path { get; set; } = "";
    /// <summary>added, modified, deleted or renamed.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Lines added and removed; null when T-Rex could not compare (binary or very large files).</summary>
    public int? Added { get; set; }
    public int? Removed { get; set; }
    /// <summary>Previous path of a renamed file.</summary>
    public string OldPath { get; set; } = "";
    /// <summary>
    /// True when T-Rex put this file back to its earlier content, so the change is no longer in the working tree. Everything else the row
    /// records is kept: the kind, the lines and the old path are what the turn did, and memory recording and artifact lists read them.
    /// </summary>
    public bool Reverted { get; set; }
}

public sealed class Outcome
{
    public int Blocked { get; set; }
    public bool ProductionReady { get; set; }
    public string ReviewStatus { get; set; } = "";
    public string ReviewDetail { get; set; } = "";
    /// <summary>Monotonic request measurements are persisted separately from legacy timestamp estimates.</summary>
    public string ElapsedSource { get; set; } = "";
    public string Headline { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Verification { get; set; } = "";
    public List<string> WhatHappened { get; set; } = [];
    public List<string> Results { get; set; } = [];
    public int Tasks { get; set; }
    public int Done { get; set; }
    public int Failed { get; set; }
    public int Cancelled { get; set; }
    public double Seconds { get; set; }
    public string PrimaryFailure { get; set; } = "";
    /// <summary>What T-Rex or the user can try next, most useful first.</summary>
    public List<RecoveryOption> Recovery { get; set; } = [];
}

/// <summary>One next step offered after a failure or when a capability is missing. Kind names a <see cref="Trex.Core.Orchestration.RecoveryKind"/>.</summary>
public sealed class RecoveryOption
{
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Argument { get; set; } = "";
}

public sealed class PendingQuestion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string From { get; set; } = "";
    public string Question { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public List<InteractiveQuestion> Questions { get; set; } = [];
    public int CurrentIndex { get; set; }
    public bool Completed { get; set; }
    public string TaskId { get; set; } = "";
    public string AgentId { get; set; } = "";
    /// <summary>The conversation that asked. A run in the background must never show its question inside another chat.</summary>
    public string SessionId { get; set; } = "";
}

/// <summary>One agent's outcome for one skill in a chat. Presentation only: it records what T-Rex handed over, not what the provider used.</summary>
public sealed class SkillDelivery
{
    public string Agent { get; set; } = "";
    public string AgentName { get; set; } = "";
    public string Skill { get; set; } = "";
    public string SkillName { get; set; } = "";
    public bool Given { get; set; }
    public string Reason { get; set; } = "";
    /// <summary>The agent's reply or its commands named the skill or opened its folder: evidence it used it, not proof.</summary>
    public bool Used { get; set; }
}

public sealed class Session
{
    /// <summary>The skills this one conversation added or removed. They belong to the chat and never carry over into another chat.</summary>
    public Dictionary<string, bool>? SkillOverrides { get; set; }
    /// <summary>What each agent was actually given for this chat: one entry per agent and skill, with the reason when it was withheld.
    /// Written at dispatch, so the screen can show a skill as given or withheld for a named agent instead of for the request as a whole.</summary>
    public List<SkillDelivery> SkillDelivery { get; set; } = [];
    /// <summary>Agents chosen for this chat (null = the project's or app's usual agents). Another chat never sees this choice.</summary>
    public List<string>? AgentIds { get; set; }
    /// <summary>Model chosen for each agent in this chat (agent id to model id). Empty or null = the agent's saved model.</summary>
    public Dictionary<string, string>? AgentModels { get; set; }
    /// <summary>Full Access belongs to this one conversation: it survives switching chats and never leaks into another chat.</summary>
    public bool FullAccess { get; set; }
    public Trex.Core.Orchestration.CollaborationDecision? ExecutionDecision { get; set; }
    public Trex.Core.Orchestration.CollaborationBudget? ExecutionBudget { get; set; }
    public List<Trex.Core.Orchestration.InvocationCheckpoint> Dispatches { get; set; } = [];
    public int BudgetToolEvents { get; set; }
    public long ReservedPromptCharacters { get; set; }
    public string BudgetExceededReason { get; set; } = "";
    public List<Trex.Core.Attachments.Attachment> InputAttachments { get; set; } = [];
    public TaskTimingLedger? Timing { get; set; }
    /// <summary>In-memory warning when history cannot be saved; never converts a provider outcome into a storage failure.</summary>
    public string PersistenceWarning { get; set; } = "";
    public List<RecoveryCheckpoint> RecoveryCheckpoints { get; set; } = [];
    public List<RuntimeEvent> Events { get; set; } = [];
    public long EventSequence { get; set; }
    public long DroppedEvents { get; set; }
    /// <summary>Actual selected context and recipient for agent invocations; empty for older sessions.</summary>
    public List<MemoryUse> MemoryUses { get; set; } = [];
    public List<MemoryToolUse> MemoryToolUses { get; set; } = [];
    /// <summary>Bounded observed terminal events. Model claims never populate this list.</summary>
    public List<SessionCommandEvidence> CommandEvidence { get; set; } = [];
    public string MemoryCaptureError { get; set; } = "";
    /// <summary>Conservative source provenance retained across retries and permission changes.</summary>
    public bool MemoryContextHadImports { get; set; }
    public bool MemoryContextHadGlobal { get; set; }
    public bool HadSubmittedMemoryContext { get; set; }
    public const int CurrentSchema = 2;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public string Id { get; set; } = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
    public string Project { get; set; } = "";
    public bool Projectless { get; set; }
    public string Request { get; set; } = "";
    public bool UsesWorkspaceMcp { get; set; }
    public string Title { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>
    /// When the request now on screen started. A session is the whole chat, so its CreatedAt answers "how long has this
    /// conversation existed"; this answers "how long has this request been running", which is what the live totals mean.
    /// Set when a request starts and left alone when it ends.
    /// </summary>
    /// <summary>Waiting plus paused seconds the chat's ledger had already recorded when the current request started. The ledger is per chat; a request's own waiting is the ledger's total minus this.</summary>
    public double RequestExemptBaselineSeconds { get; set; }
    public DateTimeOffset? CurrentRequestStartedAt { get; set; }
    /// <summary>The request ended because the person refused an approval, not because they pressed Stop. Both record as Cancelled; this says which, so no screen guesses.</summary>
    public bool EndedByDenial { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Authoritative request completion instant; UpdatedAt may change when a saved session is edited.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Running;
    public DateTimeOffset? ResultAcceptedAt { get; set; }
    public string Leader { get; set; } = "";
    public string Team { get; set; } = "";
    public List<string> Agents { get; set; } = [];
    public List<string> Skills { get; set; } = [];
    public string ClonedFrom { get; set; } = "";
    public string ContinuedFrom { get; set; } = "";
    /// <summary>Set on a side thread: the first session of the chat it was opened from. Empty on a main chat. A thread is an ordinary session otherwise.</summary>
    public string ParentSessionId { get; set; } = "";
    /// <summary>How T-Rex handled the request: chat, ask, plan or build.</summary>
    public string Mode { get; set; } = "build";
    /// <summary>The composer mode the user chose (auto, ask, plan, build).</summary>
    public string ChosenMode { get; set; } = "";
    /// <summary>Capabilities the request needed, in plain words.</summary>
    public List<string> Needs { get; set; } = [];
    public string Efficiency { get; set; } = "";
    public List<TaskItem> Tasks { get; set; } = [];
    public List<AgentMessage> Messages { get; set; } = [];
    public List<TimelineEntry> Timeline { get; set; } = [];
    public List<RunRecord> Runs { get; set; } = [];
    public string PartialResponse { get; set; } = "";
    /// <summary>What the person sent while the request ran, oldest first, each with its place in the work.</summary>
    public List<LiveMessage> LiveMessages { get; set; } = [];
    /// <summary>
    /// Set by /compact or the Compact Context button on the latest turn of a conversation: a short summary that replaces every
    /// turn up to and including this one when the next request builds its conversation context. Empty = never compacted.
    /// </summary>
    public string CompactedSummary { get; set; } = "";
    public DateTimeOffset? CompactedAt { get; set; }
    public int DroppedRuns { get; set; }
    public List<Artifact> Artifacts { get; set; } = [];
    public List<FileChange> Changes { get; set; } = [];
    /// <summary>Library folders this request installed (a Python environment, node_modules), relative to its folder. Their files are not changes.</summary>
    public List<string> InstalledFolders { get; set; } = [];
    public Dictionary<string, UsageReport> Usage { get; set; } = new();
    public List<string> Answers { get; set; } = [];
    public PendingQuestion? Question { get; set; }
    public List<PendingQuestion> QuestionHistory { get; set; } = [];
    public string SnapshotRef { get; set; } = "";
    public Outcome? Outcome { get; set; }
    /// <summary>Process running this session; lets another T-Rex process tell a live session from a crashed one.</summary>
    public int OwnerPid { get; set; }
    public DateTimeOffset OwnerStarted { get; set; }
}

/// <summary>Advisory context actually sent to one agent invocation.</summary>
public sealed record MemoryUse(string Agent, string Provider, string Task, Trex.Core.Memory.MemoryContext Context);
public sealed record MemoryToolUse(string Agent, string Provider, string Operation, string Text, DateTimeOffset At);
public sealed record SessionCommandEvidence(string Id, string Agent, string Task, string Command, string Output, int? ExitCode, bool Finished, RuntimeEventSource Source = RuntimeEventSource.Provider);

/// <summary>Small record kept in the session index for fast listing.</summary>
public sealed class SessionSummary
{
    public bool ProductionReady { get; set; }
    /// <summary>The review outcome behind an output-ready result, so a list row can say which one happened.</summary>
    public string ReviewStatus { get; set; } = "";
    /// <summary>Bounded per-model projection from retained runs; no session file scan is needed for usage navigation.</summary>
    public UsageContributionSnapshot? Contributions { get; set; }
    public string Team { get; set; } = "";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Project { get; set; } = "";
    public bool Projectless { get; set; }
    public SessionStatus Status { get; set; }
    /// <summary>
    /// The process that saved the session, so cleanup can tell a request that is still running from one a closed window left behind.
    /// Zero on an index written by an older version, which reads as "no process": that session is eligible for cleanup.
    /// </summary>
    public int OwnerPid { get; set; }
    /// <summary>The snapshot taken before this session's first write, so deleting the session can remove the reference it left behind.</summary>
    public string SnapshotRef { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<string> Agents { get; set; } = [];
    public int Tasks { get; set; }
    public int Messages { get; set; }
    public string Mode { get; set; } = "";
    public string ContinuedFrom { get; set; } = "";
    /// <summary>See <see cref="Session.ParentSessionId"/>.</summary>
    public string ParentSessionId { get; set; } = "";
    /// <summary>See <see cref="Session.EndedByDenial"/>.</summary>
    public bool EndedByDenial { get; set; }
    public string Efficiency { get; set; } = "";
    /// <summary>Usage per agent id, as the agents reported it.</summary>
    public Dictionary<string, Trex.Core.Agents.UsageReport> Usage { get; set; } = new();
}
