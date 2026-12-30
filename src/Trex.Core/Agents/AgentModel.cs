using Trex.Core.Platform;

namespace Trex.Core.Agents;

/// <summary>Status vocabulary shown for every agent, tool and integration.</summary>
public enum AgentStatus
{
    /// <summary>T-Rex has an adapter, the tool is installed and its health check passed.</summary>
    Supported,
    /// <summary>Available but not yet checked (health check pending or skipped).</summary>
    Available,
    /// <summary>T-Rex has an adapter but the tool is not installed.</summary>
    NotInstalled,
    /// <summary>Installed, but T-Rex has no adapter for it.</summary>
    DetectedUnsupported,
    /// <summary>The tool or integration does not exist for this operating system.</summary>
    PlatformUnsupported,
    /// <summary>Installed but the user must sign in first.</summary>
    AuthRequired,
    /// <summary>Installed but the health check failed.</summary>
    Broken,
    Unknown,
    /// <summary>T-Rex has the capability but nothing is configured for it yet: nothing to run and nothing broken.</summary>
    SetupNeeded,
}

public static class AgentStatusText
{
    public static string Label(AgentStatus status) => status switch
    {
        AgentStatus.Supported => "Ready",
        AgentStatus.Available => "Installed",
        AgentStatus.NotInstalled => "Not installed",
        AgentStatus.DetectedUnsupported => "Detected, cannot drive",
        AgentStatus.PlatformUnsupported => "Not available on this system",
        AgentStatus.AuthRequired => "Sign-in required",
        AgentStatus.Broken => "Not working",
        AgentStatus.SetupNeeded => "Setup needed",
        _ => "Unknown",
    };

    /// <summary>Machine-readable code used in reports and the CLI.</summary>
    public static string Code(AgentStatus status) => status switch
    {
        AgentStatus.Supported => "SUPPORTED",
        AgentStatus.Available => "AVAILABLE",
        AgentStatus.NotInstalled => "NOT_INSTALLED",
        AgentStatus.DetectedUnsupported => "DETECTED_UNSUPPORTED",
        AgentStatus.PlatformUnsupported => "PLATFORM_UNSUPPORTED",
        AgentStatus.AuthRequired => "AUTH_REQUIRED",
        AgentStatus.Broken => "BROKEN",
        AgentStatus.SetupNeeded => "SETUP_NEEDED",
        _ => "UNKNOWN",
    };
}

public enum Capability
{
    ReadFiles, WriteFiles, RunCommands, WebResearch, Browser, CodeReview, Testing, Planning, Debugging, Mcp, Images, Documents, Skills,
    RasterGeneration, ImageEditing, VideoProduction,
}

/// <summary>Implemented image input path. Model vision can still be unknown.</summary>
public enum ImageTransportKind { None, NativeImageFlag, FileArgument, WorkspaceReadTool, HttpImagePayload }

/// <summary>Where the prompt and project content are processed.</summary>
public enum PrivacyKind { Local, Cloud, Mixed, Unknown }

public enum AdapterStability { Stable, Beta }

public sealed record AgentDetection
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public AgentStatus Status { get; init; }
    public string? Path { get; init; }
    public string Version { get; init; } = "";
    public string Reason { get; init; } = "";
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Token and cost figures exactly as the agent reported them. Null fields mean "not reported".</summary>
public sealed record UsageReport
{
    public long? ContextTokens { get; init; }
    public long? ContextLimit { get; init; }
    public long? RequestCount { get; init; }
    public bool IsPartialAggregate { get; init; }
    public IReadOnlyDictionary<string, string> RawMetadata { get; init; } = new Dictionary<string, string>();
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public long? CachedInputTokens { get; init; }
    /// <summary>Reasoning tokens, when the agent reports them separately.</summary>
    public long? ReasoningTokens { get; init; }
    /// <summary>Cost exactly as the agent reported it; T-Rex never estimates it.</summary>
    public decimal? CostUsd { get; init; }
    public string Source { get; init; } = "";

    public static UsageReport? Combine(UsageReport? a, UsageReport? b)
    {
        if (a is null) return b;
        if (b is null) return a;
        static long? Add(long? x, long? y) => x is null && y is null ? null : (x ?? 0) + (y ?? 0);
        return new UsageReport
        {
            InputTokens = Add(a.InputTokens, b.InputTokens), OutputTokens = Add(a.OutputTokens, b.OutputTokens),
            CachedInputTokens = Add(a.CachedInputTokens, b.CachedInputTokens), ReasoningTokens = Add(a.ReasoningTokens, b.ReasoningTokens),
            CostUsd = a.CostUsd is null && b.CostUsd is null ? null : (a.CostUsd ?? 0) + (b.CostUsd ?? 0),
            Source = a.Source == b.Source ? a.Source : "combined",
            RequestCount = Add(a.RequestCount, b.RequestCount),
            RawMetadata = a.RawMetadata.Concat(b.RawMetadata).GroupBy(pair => pair.Key).Take(40).ToDictionary(group => group.Key, group => group.Last().Value),
            IsPartialAggregate = a.IsPartialAggregate || b.IsPartialAggregate || a.InputTokens is null || b.InputTokens is null || a.OutputTokens is null || b.OutputTokens is null || a.CostUsd is null != (b.CostUsd is null),
        };
    }
}

/// <summary>
/// An MCP server made available to an agent for one run: either a local
/// command (stdio) or a hosted endpoint (<see cref="Url"/>). Secret values are
/// passed only through environment variables named here.
/// </summary>
public sealed record McpServerSpec(string Name, string Command, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> SecretEnvironment, string? Url = null, string? BearerEnvironmentVariable = null, string SkillId = "",
    IReadOnlyDictionary<string, string>? SecretHeaders = null)
{
    public bool IsRemote => !string.IsNullOrEmpty(Url);

    /// <summary>
    /// The configuration file that names this server, for an agent that reads its servers from a file it can be pointed at (OpenCode:
    /// OPENCODE_CONFIG). Empty when the agent reads the server from its own configuration or from the project.
    /// </summary>
    public string ConfigFile { get; init; } = "";

    /// <summary>
    /// The named headers a hosted server receives (for example X-API-Key), each mapped to the secret it carries: header name to the key
    /// in <see cref="SecretEnvironment"/>. Only headers whose secret is set are returned.
    /// </summary>
    public IEnumerable<KeyValuePair<string, string>> HeaderValues() =>
        (SecretHeaders ?? new Dictionary<string, string>()).Where(header => SecretEnvironment.GetValueOrDefault(header.Value) is { Length: > 0 })
            .Select(header => KeyValuePair.Create(header.Key, SecretEnvironment[header.Value]));

    /// <summary>
    /// T-Rex's explicit decision that this server's tools may run without the agent's own approval prompt, because T-Rex checks every call
    /// itself (the T-Rex control server checks the user's switches on each call). False by default: an agent that cannot prompt then refuses
    /// the server's write tools instead of running them unasked.
    /// </summary>
    public bool ToolsPreApproved { get; init; }
}

/// <summary>Instructions from an enabled skill, offered to the agent.</summary>
/// <param name="Guidance">What the skill is and when it fits, written for the agent that decides whether to reach for it.</param>
public sealed record SkillContext(string Id, string Name, string Description, string Folder, string? InlineInstructions, string? Guidance = null)
{
    /// <summary>
    /// The user or the planning model chose this skill for the task being run, so the agent is told to read and apply it rather than
    /// being handed it as one optional idea among many (agents skipped chosen skills when every skill read as optional).
    /// </summary>
    public bool Assigned { get; init; }
    /// <summary>Why it was chosen for this task, when the planning model said so.</summary>
    public string AssignedReason { get; init; } = "";
}

public sealed record AgentInvocation
{
    internal bool WorkspaceMcpOnly { get; init; }
    /// <summary>The built-in T-Rex control server is connected for this run (see TrexControlBridge).</summary>
    public bool ControlBridgeAvailable { get; init; }
    /// <summary>Maximum adapter invocations made by the T-Rex tool gateway. Native agents' internal model calls are not observable here.</summary>
    public int AdapterRunLimit { get; init; } = 20;
    public Trex.Core.Memory.MemoryTools? MemoryTools { get; init; }
    public required string Prompt { get; init; }
    /// <summary>Messages the person sends while this call runs, for an adapter that can take them.</summary>
    public LiveInput? Live { get; init; }
    public required string WorkingDirectory { get; init; }
    /// <summary>
    /// The folder the request is about, when it is not the folder the agent starts in (a chat reply starts in a scratch folder).
    /// An adapter that can be told which folders are the work may use it; empty for a request with no project.
    /// </summary>
    public string ProjectFolder { get; init; } = "";
    public bool AllowWrites { get; init; }
    public bool AllowNativeWorkspaceAutonomy { get; init; }
    /// <summary>
    /// The access level for this agent's own CLI: the user's level (Settings, per agent), or Full under T-Rex's Full Access. Applied to every call;
    /// see <see cref="NativeAccess"/>.
    /// </summary>
    public NativeAccessLevel NativeAccess { get; init; }
    /// <summary>
    /// Crash-recovery inspection only (a read-only recovery request, or a clarification task resumed after a crash): an adapter that can enforce
    /// read-only execution (<see cref="IAgentAdapter.CanEnforceReadOnly"/>) does so, so that recovery never replays a write. Never set for normal work.
    /// </summary>
    public bool RecoveryReadOnly { get; init; }
    /// <summary>
    /// A user switch forbids project writes for this call: Write project files off, the project or this agent set to read-only, or a read-only
    /// department. Every native adapter turns it into its CLI's own read-only mode. Unlike <see cref="AllowWrites"/>, which is also false for every
    /// ordinary chat, question and plan call that has no files to change, this is set only by a switch the user turned off, so the normal path
    /// keeps the agent's own defaults.
    /// </summary>
    public bool WritesSwitchedOff { get; init; }
    /// <summary>
    /// A user switch forbids shell commands for this call (Run commands off, without Full Access). Every native adapter turns it into its CLI's
    /// own setting that does not run or pre-approve commands. Unlike <see cref="AllowCommands"/>, it is never set by a plan or a request kind.
    /// </summary>
    public bool CommandsSwitchedOff { get; init; }
    /// <summary>
    /// The user's MCP tools switch is off for this call (without Full Access), so T-Rex supplies no connected servers. Claude Code is then started
    /// with only the servers T-Rex supplies (--strict-mcp-config), so the servers set up in Claude Code itself are not started either. With the
    /// switch on, an agent keeps the servers set up in its own configuration.
    /// </summary>
    public bool McpSwitchedOff { get; init; }
    public Guid? NativeConversationId { get; init; }
    /// <summary>
    /// Whether the agent may run shell commands. Closed when not set, like <see cref="AllowWrites"/>, so an invocation that forgets the
    /// flag grants no shell access; every construction site sets it explicitly from the run's permissions.
    /// </summary>
    public bool AllowCommands { get; init; }
    /// <summary>
    /// The agent may run any shell command. Only the user's Full Access sets this; otherwise agents that take command rules get
    /// <see cref="Orchestration.CommandPolicy"/>'s read-only list plus <see cref="ApprovedCommands"/>, and T-Rex asks about any other command.
    /// </summary>
    public bool AllowAnyCommand { get; init; }
    /// <summary>Exact command lines the user approved in this request after the agent was denied them.</summary>
    public IReadOnlyList<string> ApprovedCommands { get; init; } = [];
    /// <summary>The run may use the network (the internet and servers on this computer). Only adapters with a network switch use it.</summary>
    public bool AllowNetwork { get; init; }
    public string? Model { get; init; }
    public string? Effort { get; init; }
    /// <summary>Model the agent should use for subagents it creates itself. Applied by adapters that support it.</summary>
    public string? SubagentModel { get; init; }
    /// <summary>False asks an agent that supports it to work without sub-agents. True leaves the agent's own behavior.</summary>
    public bool SubagentsEnabled { get; init; } = true;
    /// <summary>Upper limit on concurrent sub-agents for agents that document one. 0 keeps the agent's own limit.</summary>
    public int MaxSubagents { get; init; }
    /// <summary>Only for agents that declare support (see <see cref="ModelSettingsSupport"/>).</summary>
    public double? Temperature { get; init; }
    public int? ContextWindow { get; init; }
    /// <summary>Optional OpenAI-compatible endpoint (only adapters that declare support use it).</summary>
    public ProviderEndpoint? Provider { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan ToolTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public IReadOnlyList<SkillContext> Skills { get; init; } = [];
    public IReadOnlyList<McpServerSpec> McpServers { get; init; } = [];
    /// <summary>
    /// T-Rex's own tools that never ask the person anything (TrexControlBridge.Lease, openOnly), handed to an agent that takes tool servers as
    /// ordinary tools of its own. Its other tools stay with the gateway, which asks about each exact call.
    /// </summary>
    public McpServerSpec? OwnTools { get; init; }
    /// <summary>
    /// Asks the person the questions an agent sends and gives their answer back inside the same run (tool ask_person). Null: the agent asks in
    /// its reply, which ends the run.
    /// </summary>
    public Func<System.Text.Json.JsonElement, CancellationToken, Task<string>>? AskPerson { get; init; }
    /// <summary>Use T-Rex's gateway even when this adapter has native MCP (for resource-only servers).</summary>
    public bool ForceGateway { get; init; }
    /// <summary>Optional exact server/tool allowlist. Null allows the approved request's tools; empty permits no calls.</summary>
    public IReadOnlySet<string>? AllowedMcpTools { get; init; }
    /// <summary>Fixed arguments for constrained connection probes; model-provided arguments cannot broaden them.</summary>
    public IReadOnlyDictionary<string, string>? FixedMcpArguments { get; init; }
    /// <summary>Files the user attached, already copied and converted by T-Rex.</summary>
    public IReadOnlyList<Trex.Core.Attachments.Attachment> Attachments { get; init; } = [];
    public string Label { get; init; } = "";
    /// <summary>Explicit, user-visible progress: tool steps and short status lines. Never model reasoning.</summary>
    public Action<AgentActivity>? OnActivity { get; init; }
    /// <summary>Public response text received so far, excluding reasoning and tool arguments.</summary>
    public Action<string>? OnResponseText { get; init; }
    public Action<int>? OnProcessStarted { get; init; }
    /// <summary>
    /// T-Rex asks the user before every connected-tool call that a trusted source has not classified as read-only.
    /// The approval names the exact server identity, tool and canonical arguments. Null means such calls are denied.
    /// </summary>
    public Func<Trex.Core.Connections.McpCallApproval, CancellationToken, Task<bool>>? ApproveSensitiveTool { get; init; }

    /// <summary>
    /// The agent works only with the MCP servers T-Rex supplies (Spino's computer-control tools): none of its own built-in tools, and the
    /// supplied tools given to the model at once rather than found by a search first. Agents that can't narrow their tools ignore it.
    /// </summary>
    public bool OnlySuppliedTools { get; init; }
    /// <summary>
    /// Trusted read-only classification supplied by T-Rex itself (never by the server): the server definition object T-Rex
    /// created and the tool name. Calls it accepts run without a per-call approval. Null trusts nothing.
    /// </summary>
    public Func<McpServerSpec, string, bool>? TrustedReadOnlyMcpTool { get; init; }
    /// <summary>Rechecks connection identity and permissions immediately before a gateway operation.</summary>
    public Func<string, string, bool>? ValidateMcpCall { get; init; }
}

public enum ActivityKind { Status, ToolStarted, ToolFinished, Output }

public enum AgentSurface { Activity, Browser, Terminal }

public sealed record AgentActivity(ActivityKind Kind, string Text)
{
    public string Command { get; init; } = "";
    /// <summary>What the command is for, in the agent's own words, when it says so.</summary>
    public string Purpose { get; init; } = "";
    public string? Stdout { get; init; }
    public string? Stderr { get; init; }
    public double? Seconds { get; init; }
    public string State { get; init; } = "";
    public Trex.Core.Sessions.RuntimeEventKind? EventKind { get; init; }
    public Trex.Core.Sessions.RuntimeEventSource Source { get; init; } = Trex.Core.Sessions.RuntimeEventSource.Provider;
    public string NativeType { get; init; } = "";
    public string ParentId { get; init; } = "";
    public string ChildAgent { get; init; } = "";
    public string Path { get; init; } = "";
    public string Detail { get; init; } = "";
    public UsageReport? Usage { get; init; }
    public AgentSurface Surface { get; init; } = AgentSurface.Activity;
    public string Id { get; init; } = "";
    public Uri? Url { get; init; }
    public int? ExitCode { get; init; }
    public string WorkingDirectory { get; init; } = "";
    /// <summary>The provider explicitly rejected this identified operation before execution.</summary>
    public bool ExecutionPrevented { get; init; }
}

public enum RunOutcome { Ok, NoResult, Failed, TimedOut, Cancelled, StartFailed, AuthRequired, Unavailable }

/// <summary>One actual T-Rex adapter call. Native agents may make additional internal calls that are not exposed.</summary>
public sealed record AdapterCallUsage(string ReportedModel, UsageReport? Usage, double? Seconds, string Outcome = "");

public sealed record AgentRunResult
{
    public Trex.Core.Runtime.ProcessOutcome? ProcessOutcome { get; init; }
    public string? HostTermination { get; init; }
    public bool StreamsIncomplete { get; init; }
    public Guid? NativeConversationId { get; init; }
    public IReadOnlyList<AgentOutputArtifact> OutputArtifacts { get; init; } = [];
    public string FailureStage { get; init; } = "";
    /// <summary>Bounded, sanitized public diagnostics; never private reasoning.</summary>
    public string Diagnostics { get; init; } = "";
    public string ReportedModel { get; init; } = "";
    public IReadOnlyList<AdapterCallUsage> AdapterCalls { get; init; } = [];
    public bool SideEffectsPossible { get; init; }
    internal bool DispatchBudgetBlocked { get; init; }
    public ProviderFailure? Failure { get; init; }
    public RunOutcome Outcome { get; init; }
    /// <summary>Shell commands the agent wanted but its command rules denied. T-Rex asks the user about each and may run the call again.</summary>
    public IReadOnlyList<string> DeniedCommands { get; init; } = [];
    public string Text { get; init; } = "";
    /// <summary>
    /// The text this call had already streamed when it stopped, successful or not. Empty when the agent produced none. A recovery
    /// checkpoint keeps it so a continuation goes on from the half-written answer instead of starting over.
    /// </summary>
    public string PartialText { get; init; } = "";
    // Do not promote a provider's contradicted completion claim to a saved partial answer.
    internal bool SuppressUnverifiedPartial { get; init; }
    public string Reason { get; init; } = "";
    /// <summary>Set when the agent's CLI refused the user's access level and the run moved down a level; shown to the user with the CLI's reason.</summary>
    public string AccessNotice { get; init; } = "";
    /// <summary>True when the failure happened before meaningful work, so another agent may retry.</summary>
    public bool FallbackEligible { get; init; }
    public UsageReport? Usage { get; init; }
    public string CommandLine { get; init; } = "";
    public int Pid { get; init; }
    public int? ExitCode { get; init; }
    public TimeSpan Duration { get; init; }
    public bool Success => Outcome == RunOutcome.Ok && (!string.IsNullOrWhiteSpace(Text) || OutputArtifacts.Count > 0);
}

/// <summary>Binary output returned by a media-capable adapter, never inferred from vision input support.</summary>
public sealed record AgentOutputArtifact(string Name, string MediaType, byte[] Content);

/// <summary>
/// Which model settings an agent actually accepts. The Agents page shows only
/// these controls; a setting the agent cannot use is never offered.
/// </summary>
public sealed record ModelSettingsSupport
{
    public bool SupportsModelSelection { get; init; } = true;
    public bool SupportsReasoningEffort => ReasoningEfforts.Count > 0;
    /// <summary>Effort values the agent's command line accepts (from its documented flags).</summary>
    public IReadOnlyList<string> ReasoningEfforts { get; init; } = [];
    public bool SupportsTemperature { get; init; }
    /// <summary>True when the agent can send images to its model (per model where the agent reports it).</summary>
    public bool SupportsVision { get; init; }
    /// <summary>The agent itself uses tools (reads files, runs commands).</summary>
    public bool SupportsTools { get; init; }
    public bool SupportsContextWindowSelection { get; init; }
    /// <summary>The agent can be pointed at another OpenAI-compatible endpoint.</summary>
    public bool SupportsCustomEndpoint { get; init; }
    /// <summary>Where the facts above come from, shown under Advanced.</summary>
    public string Source { get; init; } = "";
}

/// <summary>
/// Connects T-Rex to one AI agent or runtime through a fixed, documented
/// interface. Adapters never run arbitrary commands.
/// </summary>
public interface IAgentAdapter
{
    string Id { get; }
    string Name { get; }
    string Provider { get; }
    string Description { get; }
    AdapterStability Stability { get; }
    IReadOnlySet<Capability> Capabilities { get; }
    /// <summary>Documented mechanism this adapter uses to expose images to its model.</summary>
    ImageTransportKind ImageTransport => ImageTransportKind.None;
    /// <summary>True when the adapter can let the agent edit project files.</summary>
    bool CanWriteFiles { get; }
    /// <summary>False for agents that can work on files but should not plan for a team while a stronger agent is available.</summary>
    bool FollowsPlanningProtocol => true;
    /// <summary>True only when the agent has native subagents and a documented way to choose their model per run.</summary>
    bool SupportsSubagentModel => false;
    /// <summary>True when each run can be given tool servers of its own, so T-Rex can answer tool calls inside the run (HostedToolServer).</summary>
    bool TakesToolServers => false;
    /// <summary>Sub-agent switches T-Rex can pass to this agent (disable, limit, model). None unless the CLI documents them.</summary>
    SubagentSupport Subagents => SubagentSupport.NotControllable;
    /// <summary>Read-only execution is enforced by the adapter's process/API boundary, not a prompt alone.</summary>
    bool CanEnforceReadOnly => false;
    /// <summary>Characters per token this agent's models average, for prompt budgeting. Declared data: the engine never branches on the agent id.</summary>
    double CharsPerToken => 3.0;
    /// <summary>Tokens the provider adds around every prompt, for prompt budgeting.</summary>
    int PromptOverheadTokens => 128;
    /// <summary>True when the agent's process can stop before any tool work for a transient reason. T-Rex then checks its health and retries once.</summary>
    bool RetriesOnceAfterEarlyStop => false;
    /// <summary>Operating systems where the agent itself exists.</summary>
    IReadOnlySet<OsKind> SupportedPlatforms { get; }
    /// <summary>How many runs of this agent may execute at the same time.</summary>
    int MaxConcurrentRuns { get; }
    /// <summary>Model settings this agent accepts.</summary>
    ModelSettingsSupport ModelSettings { get; }
    PrivacyKind PrivacyFor(string? model);
    /// <summary>Where the data goes, in plain words (e.g. "OpenAI cloud").</summary>
    string DataDestination(string? model);

    AgentDetection Detect(IPlatformService platform);
    Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken);
    /// <summary>Official install and sign-in strategy for this agent.</summary>
    AgentSetupInfo Setup { get; }
    /// <summary>False when the sign-in check could start a sign-in itself; T-Rex then runs it only when the user asks.</summary>
    bool PassiveAuthCheck { get; }
    /// <summary>Checks sign-in without using model quota (status command or local markers only).</summary>
    Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken);
    /// <summary>Models the agent itself reports; <see cref="ModelDiscoveryStatus.Unavailable"/> when it has no reliable list.</summary>
    Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken);
    Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken);
}
