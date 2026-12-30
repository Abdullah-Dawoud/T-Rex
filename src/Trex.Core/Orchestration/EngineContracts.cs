using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>AllowForSession also switches the request that asked to Trust this session (RequestEngine.TrustThisSession).</summary>
/// <summary>
/// What a person answered an approval with. <see cref="Stopped"/> is the person ending the run while the question is open: it is not a refusal, and a
/// host that has no value for it has to answer <see cref="Deny"/>, which is how a stopped run came to carry a refusal sentence.
/// </summary>
public enum ApprovalDecision { Allow, AllowAndTrust, Deny, AllowForSession, Stopped }

public enum ApprovalRisk { Unknown, ReadOnly, WorkspaceWrite, LocalExecution, Network, ExternalWrite, Sensitive, Destructive, Financial }

/// <summary>
/// What kind of thing an action is. Only External, Irreversible and Financial ever prompt; InternalReversible runs.
/// (An explicit "ask every time" rule from the user is configuration and still applies.)
/// </summary>
public enum ApprovalCategory { InternalReversible, External, Irreversible, Financial }

/// <summary>The one classification of every tool call and action. Anything not provably reversible and internal is not InternalReversible.</summary>
public static class ApprovalClassifier
{
    /// <param name="canUndo">T-Rex saved a snapshot first, so file changes can be undone.</param>
    public static ApprovalCategory Classify(ApprovalRisk risk, bool canUndo) => risk switch
    {
        ApprovalRisk.ReadOnly => ApprovalCategory.InternalReversible,
        ApprovalRisk.WorkspaceWrite => canUndo ? ApprovalCategory.InternalReversible : ApprovalCategory.Irreversible,
        ApprovalRisk.Network or ApprovalRisk.ExternalWrite or ApprovalRisk.Sensitive => ApprovalCategory.External,
        ApprovalRisk.Financial => ApprovalCategory.Financial,
        // Local execution cannot be shown to be reversible, and an unclassified request is never assumed to be safe.
        _ => ApprovalCategory.Irreversible,
    };

    public static ApprovalCategory Classify(ActionKind action, bool canUndo) => action switch
    {
        ActionKind.ReadFiles => ApprovalCategory.InternalReversible,
        ActionKind.WriteFiles => canUndo ? ApprovalCategory.InternalReversible : ApprovalCategory.Irreversible,
        ActionKind.Browser or ActionKind.Network or ActionKind.ExternalCommunication or ActionKind.ComputerControl => ApprovalCategory.External,
        _ => ApprovalCategory.Irreversible,
    };

    public static bool Prompts(ApprovalCategory category) => category != ApprovalCategory.InternalReversible;
}

public sealed record ApprovalRequest(string Title, string Detail, IReadOnlyList<string> Agents)
{
    /// <summary>True when T-Rex saved a snapshot before a file change, so it can be undone.</summary>
    public bool CanUndo { get; init; }
    /// <summary>The category of this approval. It follows from the risk and, for file changes, from whether the change can be undone.</summary>
    public ApprovalCategory Category => ApprovalClassifier.Classify(Risk, CanUndo);
    /// <summary>True when this request needs a decision from the user (every category except InternalReversible).</summary>
    public bool NeedsPrompt => ApprovalClassifier.Prompts(Category);
    /// <summary>One human line saying what is about to happen.</summary>
    public string Summary { get; init; } = "";
    /// <summary>The exact action to be performed, for example the tool call or the command.</summary>
    public string Payload { get; init; } = "";
    public string OneLine => Summary.Length > 0 ? Summary : Title;
    public string ExactAction => Payload.Length > 0 ? Payload : Target.Length > 0 ? Target : Detail;
    public string DecisionId { get; } = Guid.NewGuid().ToString("N");
    public string ToolId { get; init; } = "";
    /// <summary>The program the request runs, when known. Core-program trust is checked against this path and its hash, never the tool name.</summary>
    public string ExecutablePath { get; init; } = "";
    // Only explicitly classified, non-sensitive engine gates can be remembered.
    public string Capability { get; init; } = "";
    public string Provider { get; init; } = "";
    public string TaskId { get; init; } = "";
    public string CapabilityLabel { get; init; } = "";
    public string ProviderLabel { get; init; } = "";
    public bool SessionOnly { get; init; }
    /// <summary>
    /// True when the action only reads a copy of something and changes nothing where it lives, such as a folder outside the project.
    /// The risk line uses it so the card describes what the action can do instead of the class it was stored under.
    /// </summary>
    public bool ReadOnlyCopy { get; init; }
    public ApprovalRisk Risk { get; init; }
    public string Target { get; init; } = "";
    /// <summary>
    /// False for work that always needs its own answer, whatever blanket allowance is on (Full Access in the app, <c>--yes</c> in the CLI)
    /// and whether or not it could be remembered.
    /// </summary>
    public bool CoveredByBlanketAllowance => Risk is not (ApprovalRisk.Sensitive or ApprovalRisk.Destructive or ApprovalRisk.Financial or ApprovalRisk.ExternalWrite);
    public bool CanRemember => Capability.Length > 0 && CoveredByBlanketAllowance;
    /// <summary>Routine work that Full Access and a trusted folder may allow without asking: reads and project writes. Unclassified requests always ask.</summary>
    public bool Routine => Risk is ApprovalRisk.ReadOnly or ApprovalRisk.WorkspaceWrite;
}

/// <summary>What the desktop app or CLI provides so the engine can involve the user.</summary>
public interface IEngineHost
{
    /// <summary>Asked once per request before agents may change files (unless the project is trusted).</summary>
    Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken);
    /// <summary>Returns the user's answer, or null when the user declines to answer.</summary>
    Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken);
}

/// <summary>What installing a chosen candidate gave the run: instructions, a tool server, or both.</summary>
public sealed record CandidateInstall(SkillContext? Context, McpServerSpec? Server);

public sealed class RequestOptions
{
    public Func<bool>? NativeWorkspaceAutonomy { get; init; }
    /// <summary>Exact command lines the person chose to always allow.</summary>
    public IReadOnlyList<string> AlwaysAllowedCommands { get; init; } = [];
    /// <summary>The built-in T-Rex control server, offered to agents only while the user's Full Access grant is on.</summary>
    public McpServerSpec? ControlBridge { get; init; }
    /// <summary>The same server with only the tools that never ask the person anything (<see cref="AgentInvocation.OwnTools"/>).</summary>
    public McpServerSpec? ControlBridgeOpen { get; init; }
    /// <summary>The lead agent starts on the whole request in one session, instead of a planning, a work and a review session that each load everything again. It can hand parts back.</summary>
    public bool StartInOneSession { get; init; }
    public RunRecord? PreviousNativeConversation { get; init; }
    public string StorageRoot { get; init; } = "";
    internal Func<string, long?> StorageAvailableBytes { get; init; } = Trex.Core.Runtime.StorageCapacity.AvailableBytes;
    public DateTimeOffset? SubmittedAt { get; init; }
    /// <summary>Current-process Stopwatch timestamp captured when the user submits, before preparatory awaits.</summary>
    public long? SubmissionStamp { get; init; }
    public Trex.Core.Teams.JobTeam? Department { get; init; }
    /// <summary>
    /// Auto team mode: the keyword suggestion and the teams the planner may choose from. The planner reads the request and confirms or
    /// changes the suggestion; null when a specific team (or no team) is in use.
    /// </summary>
    public AutoTeamChoice? AutoTeams { get; init; }
    public Trex.Core.Teams.DepartmentRun? DepartmentRun { get; init; }
    public IReadOnlyDictionary<string, TeamMember> DepartmentRoleMembers { get; init; } = new Dictionary<string, TeamMember>();
    public IReadOnlyList<string> DepartmentDirectFiles { get; init; } = [];
    public Trex.Core.Memory.MemoryStore? MemoryStore { get; init; }
    public Trex.Core.Memory.MemoryGrant? MemoryGrant { get; init; }
    public Trex.Core.Connections.GraphifyExtension? ProjectGraph { get; init; }
    public string ProductionToolContext { get; init; } = "";
    internal IReadOnlyList<Trex.Core.Connections.ProductionToolStatus>? ProductionTools { get; init; }
    internal Trex.Core.Connections.ProductionTools? ProductionRegistry { get; init; }
    internal ProjectProfile? ProductionProfile { get; init; }
    internal bool ProductionSafeMode { get; init; }
    internal string SavedBlenderScriptHash { get; init; } = "";
    internal Trex.Core.Runtime.ProcessRunner? ProductionRunner { get; init; }
    public required string Project { get; init; }
    /// <summary>The request has no user-selected project; agents must not inspect the working directory.</summary>
    public bool Projectless { get; init; }
    public required string Request { get; init; }
    public required IReadOnlyList<TeamMember> Members { get; init; }
    public required TeamMember Leader { get; init; }
    public RoutingPreset Routing { get; init; } = RoutingPreset.Automatic;
    /// <summary>Per-agent confidence (10 to 100 in steps of 10), the project's value already applied. Higher confidence gets harder tasks.</summary>
    public IReadOnlyDictionary<string, int> Confidence { get; init; } = new Dictionary<string, int>();
    /// <summary>Per-agent consumption limit (10 to 100 in steps of 10): the share of the provider quota T-Rex may spend.</summary>
    public IReadOnlyDictionary<string, int> Consumption { get; init; } = new Dictionary<string, int>();
    /// <summary>Enabled agents that are not part of this request's team. Used only to propose the smallest fix when nobody on the team can take work.</summary>
    public IReadOnlyList<TeamMember> SpareMembers { get; init; } = [];
    /// <summary>Measured counters and the provider-reported quota. Null in tests that do not measure.</summary>
    public AgentLedger? Ledger { get; init; }
    /// <summary>Per-agent preferred model for the subagents that agent creates.</summary>
    public IReadOnlyDictionary<string, string> SubagentModels { get; init; } = new Dictionary<string, string>();
    /// <summary>Agent id to its backup model (same agent, other model). Tried before any other agent takes over.</summary>
    public IReadOnlyDictionary<string, string> BackupModels { get; init; } = new Dictionary<string, string>();
    /// <summary>Fast model of the same agent (agent id to model id) used only for a greeting or small talk. Empty when the setting is off.</summary>
    public IReadOnlyDictionary<string, string> QuickReplyModels { get; init; } = new Dictionary<string, string>();
    /// <summary>Per-agent sub-agent choice. Missing means the agent keeps its own behavior.</summary>
    public IReadOnlyDictionary<string, SubagentPolicy> SubagentPolicies { get; init; } = new Dictionary<string, SubagentPolicy>();
    /// <summary>The user's access level per agent id for agents whose CLI supports one (Settings; see <see cref="NativeAccess"/>). Missing means Standard.</summary>
    public IReadOnlyDictionary<string, NativeAccessLevel> NativeAccess { get; init; } = new Dictionary<string, NativeAccessLevel>();
    /// <summary>Agent that inherits unfinished work first when another agent fails. Empty means none.</summary>
    public string BackupAgent { get; init; } = "";
    /// <summary>Backup Worker: held in reserve, replaces a failed worker on a compatible task, never promoted to Leader. Empty means none.</summary>
    public string BackupWorker { get; init; } = "";
    /// <summary>Prioritized Backup Workers: the first replaces a failed worker, then the second, and so on. Empty falls back to <see cref="BackupWorker"/>.</summary>
    public IReadOnlyList<string> BackupWorkers { get; init; } = [];
    public string RoutingGuidance { get; init; } = "";
    public string Team { get; init; } = "";
    public IReadOnlyList<SkillContext> Skills { get; init; } = [];
    public IReadOnlyList<McpServerSpec> McpServers { get; init; } = [];
    /// <summary>
    /// Server definitions T-Rex itself created and reviewed as read-only (by object identity, never by name), with the tools
    /// that may run without a per-call question. Everything else a connected server offers is asked about.
    /// </summary>
    public IReadOnlyList<Trex.Core.Connections.TrustedMcpServer> TrustedReadOnlyServers { get; init; } = [];
    public Trex.Core.Connections.McpProbe? McpProbe { get; init; }
    /// <summary>The guard that ends the agents' hold on the mouse and keyboard; a released guard refuses computer-control calls for this request.</summary>
    public Trex.Core.Connections.ComputerControlGuard? ComputerControl { get; init; }
    /// <summary>Skills pinned to particular agents (skill id to agent ids). A skill not listed goes to every compatible agent.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> SkillAgents { get; init; } = new Dictionary<string, IReadOnlySet<string>>();
    public IReadOnlyDictionary<string, IReadOnlySet<string>> SkillProviderAgents { get; init; } = new Dictionary<string, IReadOnlySet<string>>();
    /// <summary>Skills the person switched off while this run was live. They stop being given to agents from the next dispatch on.</summary>
    public IReadOnlySet<string> SkillsOffForRun { get; init; } = new HashSet<string>();
    /// <summary>Revalidate installed content and permission revocations after waiting for an execution slot.</summary>
    public Func<IAgentAdapter, IReadOnlySet<string>>? ValidateSkillsForDispatch { get; init; }
    public IReadOnlyList<Trex.Core.Attachments.Attachment> Attachments { get; init; } = [];
    /// <summary>Brief of the job team in use (goal, workflow, approval rules). Empty when none.</summary>
    public string TeamBrief { get; init; } = "";
    public string ProjectInstructions { get; init; } = "";
    public IReadOnlyList<string> IgnoredFolders { get; init; } = [];
    public bool AskBeforeWrites { get; init; } = true;
    public bool ProjectWritesAllowed { get; init; } = true;
    /// <summary>A read-only crash-recovery inspection: every call runs with <see cref="Agents.AgentInvocation.RecoveryReadOnly"/>.</summary>
    public bool InspectionOnly { get; init; }
    /// <summary>Rechecks current project policy after asynchronous approvals and before artifact persistence.</summary>
    public Func<bool>? CanWriteArtifacts { get; init; }
    internal Func<bool>? CanUseWorkspaceMcp { get; init; }
    internal bool ContinueWorkspaceMcp { get; init; }
    internal Func<bool>? CanRunWorkspaceCommands { get; init; }
    internal long WorkspaceIoLimitBytes { get; init; } = 2048L * 1024 * 1024;
    internal Trex.Core.Platform.IPlatformService? WorkspacePlatform { get; init; }
    public bool AllowCommands { get; init; } = true;
    public bool SnapshotBeforeWrites { get; init; } = true;
    public int MaxParallel { get; init; } = 3;
    public CollaborationBudget Budget { get; init; } = new();
    public TimeSpan AgentTimeout { get; init; } = Timeout.InfiniteTimeSpan;
    public TimeSpan ToolTimeout { get; init; } = Timeout.InfiniteTimeSpan;
    public bool MonitorInactivity { get; init; } = true;
    /// <summary>A call that reports nothing for this long is stopped (a hung render, a command waiting on stdin). Infinite = off.</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>
    /// The stall budget of a final-delivery call (the answer, the reply, a repaired plan). A long synthesis is expected there, so the
    /// general <see cref="StallLimit"/> is not what stops it. Never shorter than <see cref="StallLimit"/>, and off while that guard is off.
    /// </summary>
    public TimeSpan DeliveryStallLimit { get; init; } = TimeSpan.FromMinutes(25);
    /// <summary>
    /// A delivery call that has already written an answer which looks finished is stopped after this much quiet instead of the longer
    /// delivery budget: the answer is there, so waiting the whole budget only keeps a program that never closes alive.
    /// </summary>
    public TimeSpan DeliveryCompleteQuietLimit { get; init; } = TimeSpan.FromSeconds(90);
    public bool AutomaticRecovery { get; init; } = true;
    /// <summary>
    /// How many times one request reconnects to the same agent after a transport interruption (a dropped stream, a DNS or network
    /// failure, an unreachable or unresponsive endpoint) before the existing chain takes over. Capped by
    /// <see cref="MaximumAutomaticHandoffs"/>: a reconnect is a handoff to the same agent.
    /// </summary>
    public int TransportRecoveryAttempts { get; init; } = 3;
    /// <summary>Total time one request may spend waiting for the provider to come back before it stops reconnecting.</summary>
    public TimeSpan TransportRecoveryWindow { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>
    /// The first wait before a reconnect attempt; it doubles per attempt up to a minute. Production keeps 2 s; tests shorten it so a
    /// reconnect can be asserted without waiting.
    /// </summary>
    internal TimeSpan TransportRecoveryDelay { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>How many automatic handoffs one request may make to the same agent.</summary>
    public int MaximumAutomaticHandoffs { get; init; } = 3;
    public int MaxRounds { get; init; } = 6;
    /// <summary>
    /// How many times another enabled agent may take over a failed agent's work without a prompt. TrexCore sets 0 when the user's
    /// "Auto failover" setting is off, which makes every switch ask first; this is the only failover switch the engine reads.
    /// </summary>
    public int MaxAutoFallbacks { get; init; } = 2;
    public RecoveryPolicy Recovery { get; init; } = new();
    /// <summary>Summary of an earlier session this request continues.</summary>
    public string PreviousContext { get; init; } = "";
    public string ContinuedFrom { get; init; } = "";
    public string ClonedFrom { get; init; } = "";
    /// <summary>How to handle the request (chat, question, plan, build) and what it needs. Null = classify as Build.</summary>
    public RequestIntent? Intent { get; init; }
    public ChatMode ChosenMode { get; init; } = ChatMode.Build;
    public ApprovalMode ApprovalMode { get; init; } = ApprovalMode.Smart;
    public PermissionSettings Permissions { get; init; } = new();
    /// <summary>
    /// The user's switches as they are now, with this request's own narrowing and live Full Access applied. Read at every connected-tool call;
    /// null means <see cref="Permissions"/> (tests and the CLI).
    /// </summary>
    public Func<PermissionSettings>? LivePermissions { get; init; }
    /// <summary>T-Rex's data folder. Its secret store is never readable by agents; copies of files outside the project are staged under it.</summary>
    public string DataRoot { get; init; } = "";
    /// <summary>Which agents and tools can do what the request needs.</summary>
    public CapabilityPlan Capabilities { get; init; } = new();
    /// <summary>Team · Auto: the registered, enabled and permitted capabilities the planning model may choose from per task.
    /// Empty (Manual) means the user decides and the model chooses nothing.</summary>
    public CapabilityCandidateSet CandidateCapabilities { get; init; } = CapabilityCandidateSet.Empty;
    /// <summary>Skills behind <see cref="CandidateCapabilities"/>. Supplied to a task only after the model chose them for it.</summary>
    public IReadOnlyList<SkillContext> CandidateSkills { get; init; } = [];
    /// <summary>Connected tools behind <see cref="CandidateCapabilities"/>, supplied per task like <see cref="CandidateSkills"/>.</summary>
    public IReadOnlyList<McpServerSpec> CandidateMcpServers { get; init; } = [];
    /// <summary>Candidates whose permissions are "ask each time" and that Full Access or Trust this session did not already cover. The planner
    /// may still choose them; the engine asks the user once, before the first step they were chosen for, and withholds them if refused.</summary>
    public IReadOnlySet<string> CandidatesNeedingConsent { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Candidates from T-Rex's catalog that are not installed yet. If the planner chooses one, the user is asked once and
    /// <see cref="InstallCandidateSkill"/> installs it from its pinned source before the step runs.</summary>
    public IReadOnlySet<string> CandidatesToInstall { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Installs one catalog skill and returns it ready to supply, or null when it could not be installed.</summary>
    public Func<string, CancellationToken, Task<CandidateInstall?>>? InstallCandidateSkill { get; init; }
    /// <summary>Where a candidate that is a hosted tool server connects, by id, so the install question can name it.</summary>
    public IReadOnlyDictionary<string, string> CandidateEndpoints { get; init; } = new Dictionary<string, string>();
    /// <summary>Address where T-Rex serves the project on this computer (empty when not needed).</summary>
    public string LocalUrl { get; init; } = "";
}

public enum AgentWorkState { Idle, Planning, Working, Reviewing, Answering, Done, Failed, Cancelled }

/// <summary>Live state of one agent for the side panel.</summary>
public sealed record AgentLiveState(string AgentId, string Name, AgentWorkState State, string TaskId, string Text, int Pid, DateTimeOffset Since);

/// <summary>One team the Auto planner may choose: its display name and the brief its tasks follow.</summary>
public sealed record AutoTeamOption(string Name, string Brief);

/// <summary>Auto team mode for one request: the keyword suggestion and every team the planner may choose instead.</summary>
public sealed record AutoTeamChoice(IReadOnlyList<string> Suggested, IReadOnlyDictionary<string, AutoTeamOption> Available);
