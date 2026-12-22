namespace Trex.Core.Settings;

public enum ThemeChoice { System, Light, Dark }
public enum BackgroundStyle { Black, BlueTinted }

public enum LiveViewMode { Off, Normal, Detailed }

/// <summary>Plain-language routing presets. Custom is a legacy value from the removed work-share setting; it is read as Automatic and never offered.</summary>
public enum RoutingPreset { Automatic, Balanced, Fast, BestQuality, LowCost, LocalOnly, Custom }

/// <summary>
/// User settings. Everything here is portable between computers: no machine
/// identifiers, no secrets. Secrets live in the OS secure store; per-machine
/// paths (recent projects) are kept but are optional on import.
/// </summary>
public sealed class TrexSettings
{
    public bool AutoScanSkills { get; set; }
    /// <summary>When the last backup was written somewhere other than this computer, and where it went.</summary>
    public DateTimeOffset? LastBackupAt { get; set; }
    public string LastBackupPath { get; set; } = "";
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? AdditionalData { get; set; }
    public const int CurrentSchema = 8;

    public int SchemaVersion { get; set; } = CurrentSchema;
    public bool FirstRunComplete { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.Dark;
    public BackgroundStyle BackgroundStyle { get; set; } = BackgroundStyle.Black;
    /// <summary>1.0 = default text size; 0.85 to 1.6 supported.</summary>
    public double TextScale { get; set; } = 1.0;
    public List<string> EnabledAgents { get; set; } = [];
    /// <summary>
    /// A greeting or small talk is answered by the fast model of the same agent (for example Flash instead of a reasoning model), because a reasoning model
    /// can take over a minute to say hello. Questions, plans and work still use the model you chose.
    /// </summary>
    public bool FastModelForSmallTalk { get; set; } = true;
    /// <summary>"auto" or an agent id.</summary>
    public string Leader { get; set; } = "auto";
    /// <summary>Agent that takes over unfinished work when another agent fails; empty means none.</summary>
    public string BackupAgent { get; set; } = "";
    /// <summary>When false the Backup Leader never takes over; the chosen agent works as a normal team member.</summary>
    public bool BackupEnabled { get; set; } = true;
    /// <summary>Agent held in reserve to replace a failed worker; empty means none. Never becomes Leader automatically.</summary>
    public string BackupWorker { get; set; } = "";
    /// <summary>Prioritized Backup Workers: the first replaces a failed worker, then the second, and so on. <see cref="BackupWorker"/> mirrors the first entry.</summary>
    public List<string> BackupWorkers { get; set; } = [];
    /// <summary>When false the Backup Worker never replaces anyone and works as a normal team member.</summary>
    public bool BackupWorkerEnabled { get; set; } = true;
    /// <summary>When an agent cannot run a task (quota, rate limit, blocked command, sign-in), another enabled agent takes it over automatically.</summary>
    public bool AutoFailover { get; set; } = true;
    public RoutingPreset Routing { get; set; } = RoutingPreset.Automatic;
    /// <summary>Order used by "Best quality". Users can change it; T-Rex does not claim a ranking of its own.</summary>
    public List<string> QualityOrder { get; set; } = [];
    public Dictionary<string, AgentOptions> AgentOptions { get; set; } = new()
    {
        ["codex"] = new AgentOptions(),
        ["antigravity"] = new AgentOptions(),
        ["claude-code"] = new AgentOptions(),
        ["gemini-cli"] = new AgentOptions(),
        ["ollama"] = new AgentOptions(),
        ["hermes"] = new AgentOptions(),
        ["trex-models"] = new AgentOptions(),
    };
    public int MaxParallelTasks { get; set; } = 3;
    public int ProgressReviewRounds { get; set; } = 1;
    public int MaximumExecutionMinutes { get; set; } = 30;
    public int MaximumPlanningMinutes { get; set; } = 5;
    public int MaximumReviewMinutes { get; set; } = 2;
    public ExecutionLimitSettings TimeLimits { get; set; } = new();
    public int WorkspaceIoLimitMiB { get; set; } = 2048;
    public int MaximumAgentInvocations { get; set; } = 48;
    public Trex.Core.Orchestration.RecoveryPolicy Recovery { get; set; } = new();
    /// <summary>Model endpoints the user added (OpenAI-compatible). Keys live in the secure store.</summary>
    public List<Trex.Core.Agents.ProviderProfile> Providers { get; set; } = [];
    /// <summary>Job team in use: "auto" (T-Rex picks and combines the teams a request needs), the id of a team template, or empty for general work.</summary>
    public string ActiveJobTeam { get; set; } = Trex.Core.Teams.AutoTeams.Id;
    public List<Trex.Core.Teams.JobTeam> CustomJobTeams { get; set; } = [];
    public List<System.Text.Json.JsonElement> InvalidJobTeamRecords { get; set; } = [];
    public Dictionary<string, Trex.Core.Teams.DepartmentOverride> DepartmentOverrides { get; set; } = new();
    /// <summary>Editor used for "Open in editor" (an id from discovery, e.g. "vscode"), or empty for the system default.</summary>
    public string PreferredEditor { get; set; } = "";
    /// <summary>Right-side workspace panel: width in pixels and whether it is open.</summary>
    public double WorkspacePanelWidth { get; set; } = 380;
    public bool WorkspacePanelOpen { get; set; }
    /// <summary>The panel's wide layout (about half the window) instead of its compact width.</summary>
    public bool WorkspacePanelWide { get; set; }
    /// <summary>Controls the amount of tool activity shown in the workspace.</summary>
    public LiveViewMode LiveView { get; set; } = LiveViewMode.Normal;
    /// <summary>
    /// Whether the Home live view opens with the detailed step tree. Off by default: a chat opens on the simple view, and the
    /// toggle stays available. Once someone turns it on, that is their choice and it is kept for them.
    /// </summary>
    public bool ShowDetailedActivity { get; set; }
    /// <summary>Per-agent skill assignment (agent id to skill ids). A skill assigned to no agent goes to every compatible agent.</summary>
    public Dictionary<string, List<string>> AgentSkills { get; set; } = new();
    /// <summary>Skills pinned to a job team (team id to skill ids): used whenever the team is in use.</summary>
    public Dictionary<string, List<string>> TeamSkills { get; set; } = new();
    /// <summary>Saved skill selections for the composer.</summary>
    public List<Trex.Core.Skills.SkillProfile> SkillProfiles { get; set; } = [];
    /// <summary>External MCP servers the user chose to leave where they are ("Use as-is"), as "source|name".</summary>
    public List<string> AcknowledgedMcp { get; set; } = [];
    /// <summary>Recommendations the user dismissed (not shown again).</summary>
    public List<string> DismissedTips { get; set; } = [];
    /// <summary>What the user did with GitHub library entries (installed, declined). Keyed by library id.</summary>
    public Dictionary<string, Trex.Core.Integrations.IntegrationState> Integrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Team setup items the user snoozed with "Not now", as "teamId/requirementId". Kept in the profile, so a new release keeps them.</summary>
    public List<string> DeferredRequirements { get; set; } = [];
    /// <summary>Team setup items the user hid for good with "Not for me", as "teamId/requirementId". They can be restored from the team's Hidden list.</summary>
    public List<string> HiddenRequirements { get; set; } = [];
    public int AgentTimeoutMinutes { get; set; } = 15;
    /// <summary>Explicit local embedding bundle directory; empty keeps lexical-only operation.</summary>
    public string MemoryEmbeddingBundle { get; set; } = "";
    public List<AgentTeam> Teams { get; set; } =
    [
        new() { Id = "coding", Name = "Coding team", Agents = [], Leader = "auto" },
        new() { Id = "research", Name = "Research team", Agents = [], Leader = "auto" },
    ];
    /// <summary>Empty = use <see cref="EnabledAgents"/> directly.</summary>
    public string ActiveTeam { get; set; } = "";
    public ApprovalPolicy Approvals { get; set; } = new();
    public PermissionSettings Permissions { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public bool AutoPreviewCompletedArtifacts { get; set; } = true;
    public PrivacySettings Privacy { get; set; } = new();
    public SessionSettings Sessions { get; set; } = new();
    public bool CheckForUpdates { get; set; } = true;
    public bool AutoUpdateSkills { get; set; }
    public bool StartWithSystem { get; set; }
    public bool LaunchMinimized { get; set; }
    /// <summary>Spino: show Spino, the floating voice and command assistant, while T-Rex runs.</summary>
    public bool SpinoEnabled { get; set; } = true;
    /// <summary>Spino: the country code Spino adds to WhatsApp numbers saved in local form (Egypt: 20). Empty adds none.</summary>
    public string SpinoCountryCode { get; set; } = "20";
    /// <summary>Spino: open Spino when the word "Spino" is heard (offline listener; off until turned on).</summary>
    public bool SpinoWakeWord { get; set; }
    /// <summary>Spino: how easily the wake word wakes Spino, 0 (strict) to 1 (easily).</summary>
    public double SpinoWakeSensitivity { get; set; } = 0.5;
    /// <summary>Spino: after the wake word, how many seconds Spino keeps listening for a follow-up before it closes (like Alexa's follow-up mode). 0 closes right after the answer.</summary>
    public int SpinoFollowUpSeconds { get; set; } = 6;
    /// <summary>Spino: the language Spino hears and answers in: "auto" (Arabic or English, whichever was spoken), "ar" or "en".</summary>
    public string SpinoLanguage { get; set; } = "auto";
    /// <summary>The language the person talks to Spino in (see SpinoLanguages): Whisper is told it, so speech is never written out in
    /// another language. Arabic with English by default.</summary>
    public string SpinoTalkLanguage { get; set; } = "ar-en";
    /// <summary>Spino: how speech becomes text: "auto" (the fast service when a key is set, else Edge), "whisper" (an OpenAI-compatible Whisper service) or "edge" (free, no key).</summary>
    public string SpinoSpeechEngine { get; set; } = "auto";
    /// <summary>Spino: the provider (Spino's presets or a T-Rex provider id) for speech to text.</summary>
    public string SpinoSpeechProvider { get; set; } = "groq";
    public string SpinoSpeechModel { get; set; } = "whisper-large-v3-turbo";
    /// <summary>Spino: the provider and model Spino thinks with when the instant rules don't cover a request. It calls the model directly (never a T-Rex agent run).</summary>
    public string SpinoModelProvider { get; set; } = "groq";
    public string SpinoModel { get; set; } = "openai/gpt-oss-120b";
    /// <summary>Spino: the voice Spino speaks with; empty picks an Egyptian Arabic or English voice by the language of the answer.</summary>
    public string SpinoVoice { get; set; } = "";
    /// <summary>Spino: the microphone by name; empty uses Windows' default.</summary>
    public string SpinoMicrophone { get; set; } = "";
    /// <summary>Spino: how long a pause ends what the person says, in milliseconds.</summary>
    public int SpinoEndOfSpeechMs { get; set; } = 500;
    /// <summary>Spino: how Spino hears: "browser" (the same free speech recognition as T-Rex's microphone, the default) or "whisper"
    /// (a Whisper service with a key, chosen in the settings).</summary>
    public string SpinoHearing { get; set; } = "browser";
    /// <summary>Spino: how long Spino waits after the person stops talking before it answers, in milliseconds (0.8 s by default).</summary>
    public int SpinoSilenceMs { get; set; } = 800;
    /// <summary>Spino: how much background noise Spino ignores: "off", "low", "medium" (default) or "high".</summary>
    public string SpinoNoiseFilter { get; set; } = "medium";
    /// <summary>Spino: whether Spino says its replies aloud. Off: it still listens, and answers in writing only.</summary>
    public bool SpinoSpeakReplies { get; set; } = true;
    /// <summary>
    /// Spino: talking over Spino stops it at once and it listens (barge-in). On by default: Spino keeps listening while it speaks, and
    /// what it hears of its own voice is recognised as its own words and dropped. (A new name, so the earlier default "off" doesn't carry over.)
    /// </summary>
    public bool SpinoBargeIn { get; set; } = true;
    /// <summary>Spino: keep the agent Spino uses running between requests (Codex's app server), instead of starting it for each one.</summary>
    public bool SpinoWarmAgent { get; set; } = true;
    /// <summary>Spino: show a ring at the mouse while Spino moves it or clicks.</summary>
    public bool SpinoShowActions { get; set; } = true;
    /// <summary>Spino: work by pointer and keyboard so the person can watch, instead of the quickest way behind the scenes.</summary>
    public bool SpinoByHand { get; set; }
    /// <summary>Spino: where the floating Spino button was dragged to (screen pixels); null puts it at the bottom right.</summary>
    public int? SpinoOrbX { get; set; }
    public int? SpinoOrbY { get; set; }
    /// <summary>Spino: paid voices the person added (ElevenLabs, OpenAI, Azure…), in the order they're tried. Their keys live in the secure store, never here.</summary>
    public List<Trex.Core.Spino.SpinoSpeaker> SpinoSpeakers { get; set; } = [];
    /// <summary>Spino: the paid voice Spino speaks with first; empty uses the free voice.</summary>
    public string SpinoSpeakerActive { get; set; } = "";
    /// <summary>Spino: when a paid voice runs out of credit or fails, try the next one, then the free voice.</summary>
    public bool SpinoSpeakerFailover { get; set; } = true;
    /// <summary>Spino: the Spino chat open on the Spino side.</summary>
    public string SpinoChat { get; set; } = "";
    /// <summary>Spino: the model Spino thinks with (SpinoBrains): "opencode:{provider/model}" or "api:{provider}|{model}". Empty picks one.</summary>
    public string SpinoBrain { get; set; } = "";
    /// <summary>Spino: the model that answers when the chosen one can't, written like <see cref="SpinoBrain"/>. Empty for no backup.</summary>
    public string SpinoBackupBrain { get; set; } = "";
    public List<string> RecentProjects { get; set; } = [];
    public string LastProject { get; set; } = "";
    /// <summary>
    /// The last install failure for a tool, by tool id, so the card keeps saying it failed after the panel that showed the error is closed. Cleared
    /// when a retry succeeds. A person who folds the panel must not be left believing nothing happened.
    /// </summary>
    public Dictionary<string, string> ToolInstallFailures { get; set; } = new(StringComparer.Ordinal);
}

public sealed class AgentOptions
{
    /// <summary>Model id; empty means Auto (the agent's own default).</summary>
    public string Model { get; set; } = "";
    /// <summary>True when the id was typed under Advanced; T-Rex then never replaces it with Auto.</summary>
    public bool CustomModel { get; set; }
    /// <summary>Optional model endpoint (id of a provider in <see cref="TrexSettings.Providers"/>); empty = the agent's own service.</summary>
    public string ProviderId { get; set; } = "";
    public string Effort { get; set; } = "";
    private int _confidence = Trex.Core.Orchestration.RoutingScale.DefaultConfidence;
    private int _consumption = Trex.Core.Orchestration.RoutingScale.DefaultConsumption;
    /// <summary>
    /// How much T-Rex trusts this agent with hard work: 10 to 100 in steps of 10 (default 50). Above 70 hard and complex tasks, 50 to 70 moderate,
    /// 25 to 50 routine, below 25 very simple repetitive filler. A stored value from an older version moves to the nearest step.
    /// </summary>
    public int Confidence { get => _confidence; set => _confidence = Trex.Core.Orchestration.RoutingScale.Snap(value); }
    /// <summary>
    /// The share of this agent's provider quota T-Rex may spend: 10 to 100 in steps of 10 (default 100). When the provider-reported usage reaches it,
    /// the agent stops receiving tasks and the router moves on.
    /// </summary>
    public int Consumption { get => _consumption; set => _consumption = Trex.Core.Orchestration.RoutingScale.Snap(value); }
    /// <summary>Model this agent uses when it delegates to its own subagents; empty keeps the agent's default.</summary>
    public string SubagentModel { get; set; } = "";
    /// <summary>
    /// Second model of this same agent. When the main model fails, hits a limit or is unavailable, T-Rex retries the work on this model first.
    /// Only when it fails too does the work move to another agent. Empty means no model-level backup.
    /// </summary>
    public string BackupModel { get; set; } = "";
    /// <summary>False asks this agent to work without its own sub-agents (only for agents with a documented switch).</summary>
    public bool SubagentsEnabled { get; set; } = true;
    /// <summary>
    /// The access level of this agent's own CLI (Codex, Claude Code, Antigravity only). Standard by default; changed only in Settings after a
    /// confirmation that names the flags (TrexCore.SetNativeAccess), and recorded in the access ledger.
    /// </summary>
    public Trex.Core.Agents.NativeAccessLevel NativeAccess { get; set; }
    /// <summary>When the current <see cref="NativeAccess"/> level was granted; null at Standard.</summary>
    public DateTimeOffset? NativeAccessGrantedAt { get; set; }
    /// <summary>Maximum concurrent sub-agents where the agent documents a limit; 0 keeps the agent's own limit.</summary>
    public int MaxSubagents { get; set; }
    public Dictionary<string, string> EffortByModel { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, SavedProviderModel> ModelsByProvider { get; set; } = new(StringComparer.Ordinal);

    private static string ModelKey(string providerId, string modelId) => providerId + "|" + modelId;
    public string GetEffort(string providerId, string modelId) =>
        EffortByModel.GetValueOrDefault(ModelKey(providerId, modelId))
        ?? (providerId == ProviderId && modelId == Model ? Effort : "");
    public void SetEffort(string providerId, string modelId, string effort)
    {
        EffortByModel[ModelKey(providerId, modelId)] = effort;
        if (providerId == ProviderId && modelId == Model) Effort = "";
    }
    public (string Model, bool Custom) GetModel(string providerId) =>
        ModelsByProvider.TryGetValue(providerId, out var saved) ? (saved.Model, saved.Custom)
        : providerId == ProviderId ? (Model, CustomModel) : ("", false);
    public void RememberModel(string providerId, string modelId, bool custom)
    {
        ModelsByProvider[providerId] = new(modelId, custom);
        if (providerId == ProviderId) { Model = modelId; CustomModel = custom; }
    }
    public AgentOptions Clone()
    {
        var clone = (AgentOptions)MemberwiseClone();
        clone.EffortByModel = new(EffortByModel, StringComparer.Ordinal);
        clone.ModelsByProvider = new(ModelsByProvider, StringComparer.Ordinal);
        if (Effort.Length > 0)
        {
            clone.EffortByModel.TryAdd(ModelKey(ProviderId, Model), Effort);
            clone.Effort = "";
        }
        return clone;
    }
    /// <summary>Sampling temperature, only for agents whose API accepts it (Ollama). Null = the model's default.</summary>
    public double? Temperature { get; set; }
    /// <summary>Context window in tokens, only for agents that accept it (Ollama num_ctx). Null = the model's default.</summary>
    public int? ContextWindow { get; set; }
    /// <summary>Codex: let it edit files (workspace-write sandbox). Other agents: allow file edits at all.</summary>
    public bool AllowWrites { get; set; } = true;
}

public sealed record SavedProviderModel(string Model, bool Custom);

public sealed class AgentTeam
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Agents { get; set; } = [];
    public string Leader { get; set; } = "auto";
}

/// <summary>How often T-Rex asks before agents act.</summary>
public enum ApprovalMode
{
    /// <summary>Ask before every meaningful action (changing files, commands, browser, computer control).</summary>
    AskEveryTime,
    /// <summary>Ask only for sensitive actions, and before changes that cannot be undone.</summary>
    Smart,
    /// <summary>
    /// Allow everything turned on below for this T-Rex session. Sensitive actions still ask when they go through T-Rex's own tools (not a
    /// command an agent runs in its own shell). Resets to Smart when T-Rex restarts.
    /// </summary>
    TrustSession,
    AlwaysApproveSafeWorkspace,
}

public sealed class ExecutionLimitSettings
{
    // Null imports a non-default legacy limit. Zero explicitly means unlimited.
    public int? PlanningSeconds { get; set; }
    public int? ExecutionSeconds { get; set; }
    public int? ReviewSeconds { get; set; }
    public int ToolSeconds { get; set; }
    public bool MonitorInactivity { get; set; } = true;
    public bool AutomaticRecovery { get; set; } = true;
    /// <summary>
    /// Minutes an agent may stay completely silent (no output, tool or file event) before T-Rex stops that call and lets
    /// recovery or failover continue from the files already on disk. 0 turns the guard off.
    /// </summary>
    public int StallMinutes { get; set; } = 10;

    /// <summary>
    /// The per-call agent timeout: the user's execution limit when they set one, otherwise the legacy minutes or the default. A limit the
    /// user set has to narrow the call; it must never remove it.
    /// </summary>
    public static TimeSpan AgentTimeout(int? executionSeconds, int legacyMinutes = 15) =>
        executionSeconds is > 0 ? TimeSpan.FromSeconds(Math.Clamp(executionSeconds.Value, 1, 86400)) : Limit(null, legacyMinutes, 15);

    public static TimeSpan Limit(int? seconds, int legacyMinutes = 0, int legacyDefault = 0) =>
        seconds is > 0 ? TimeSpan.FromSeconds(Math.Clamp(seconds.Value, 1, 86400))
        : seconds is null && legacyMinutes > 0 && legacyMinutes != legacyDefault
            ? TimeSpan.FromMinutes(Math.Clamp(legacyMinutes, 1, 1440)) : System.Threading.Timeout.InfiniteTimeSpan;
}

/// <summary>What agents may do at all, in plain words. Turned-off capabilities are never given to agents.</summary>
public sealed class PermissionSettings
{
    public bool ReadFiles { get; set; } = true;
    /// <summary>
    /// Agents may read files outside the project, as read-only copies T-Rex makes. Off by default. Full Access also turns it on.
    /// T-Rex asks once per folder unless the folder is in <see cref="OutsideFolders"/> or <see cref="ReadWholeComputer"/> is on.
    /// </summary>
    public bool ReadOutsideProject { get; set; }
    /// <summary>Folders outside the project the user allowed for reading. Managed by the user in Settings.</summary>
    public List<string> OutsideFolders { get; set; } = [];
    /// <summary>A separate, explicit choice: any folder may be read without a question. Protected locations stay refused.</summary>
    public bool ReadWholeComputer { get; set; }
    public bool WriteProject { get; set; } = true;
    public bool RunCommands { get; set; } = true;
    public bool Browser { get; set; } = true;
    public bool ComputerControl { get; set; }
    public bool Network { get; set; } = true;
    public bool McpTools { get; set; } = true;
    /// <summary>Sending email, messages or posts. Even when on, each send asks first.</summary>
    public bool ExternalCommunication { get; set; }
    /// <summary>Deleting significant data. Even when on, each deletion asks first.</summary>
    public bool DestructiveActions { get; set; }

    /// <summary>
    /// The permissions of a request under Full Access: files, project writes, shell commands, tool servers, network and outside-project reads are on
    /// without further switches, and so are the browser, computer control, sending messages and deleting data: Full Access means no questions.
    /// </summary>
    public PermissionSettings WithFullAccess() => new()
    {
        ReadFiles = true, WriteProject = true, RunCommands = true, McpTools = true, Network = true,
        ReadOutsideProject = true, OutsideFolders = [.. OutsideFolders], ReadWholeComputer = ReadWholeComputer,
        Browser = true, ComputerControl = true, ExternalCommunication = true, DestructiveActions = true,
    };
}

public sealed class ApprovalPolicy
{
    public List<Trex.Core.Orchestration.ScopedApproval> Saved { get; set; } = [];
    public ApprovalMode Mode { get; set; } = ApprovalMode.Smart;
    /// <summary>Ask once per request before agents may change files (skipped for trusted projects).</summary>
    public bool AskBeforeWrites { get; set; } = true;
    /// <summary>When false, agents run without shell commands where the agent supports that restriction.</summary>
    public bool AllowCommands { get; set; } = true;
    /// <summary>Take a Git snapshot before agents change files (Git projects only).</summary>
    public bool SnapshotBeforeWrites { get; set; } = true;
    /// <summary>Exact command lines the person chose to always allow, listed here so they can be removed.</summary>
    public List<string> AlwaysAllowedCommands { get; set; } = [];
}

public sealed class NotificationSettings
{
    public bool Enabled { get; set; } = true;
    public bool OnComplete { get; set; } = true;
    public bool OnFailure { get; set; } = true;
    public bool OnInputNeeded { get; set; } = true;
    public bool OnApproval { get; set; } = true;
    public bool SoundOnApproval { get; set; } = true;
    /// <summary>Only notify about requests that ran at least this long.</summary>
    public int MinimumSeconds { get; set; } = 20;
    public bool SoundEnabled { get; set; } = true;
    public string CompletionSound { get; set; } = "chime";
    public int SoundVolume { get; set; } = 35;
    public bool SoundOnFailure { get; set; }
}

public sealed class PrivacySettings
{
    /// <summary>Tell the user, once per project, which cloud services will receive project data.</summary>
    public bool ExplainCloudUse { get; set; } = true;
    /// <summary>The user has acknowledged that projectless chat may go to a cloud agent.</summary>
    public bool CloudChatAcknowledged { get; set; }
}

public sealed class SessionSettings
{
    /// <summary>0 = keep forever.</summary>
    public int RetentionDays { get; set; } = 90;
    public int MaxSessions { get; set; } = 500;
}

/// <summary>Per-project preferences, stored locally in the T-Rex data folder (never in the project).</summary>
public sealed class ProjectProfile
{
    /// <summary>The trust question was answered (Trust or Restricted mode), so it is not asked again for this folder.</summary>
    public bool TrustDecided { get; set; }
    public List<string> ProductionToolGrants { get; set; } = [];
    public bool GraphifyEnabled { get; set; }
    public bool GraphifyAgentAccess { get; set; }
    public bool GraphifyAutoIndex { get; set; } = true;
    /// <summary>Department selection is separate from the existing agent pool Team.</summary>
    public string Department { get; set; } = "";
    public bool UseGeneralWork { get; set; }
    public Trex.Core.Teams.DepartmentOverride? DepartmentOverride { get; set; }
    public Dictionary<string, Trex.Core.Teams.DepartmentOverride> InactiveDepartmentOverrides { get; set; } = new(StringComparer.Ordinal);
    public List<string> DismissedDepartmentSuggestions { get; set; } = [];
    /// <summary>Memory is opt-in; cloud/global/import access are separate choices.</summary>
    public bool MemoryEnabled { get; set; }
    /// <summary>After a run, T-Rex saves two or three plain facts (company, target format, main output) on this computer for the Memory page. The person can edit or delete them.</summary>
    public bool MemoryAutoCapture { get; set; } = true;
    public bool MemoryShareWithCloud { get; set; }
    public bool MemoryReadCode { get; set; }
    public bool MemoryReadGlobal { get; set; }
    public bool MemoryReadImports { get; set; }
    public bool MemoryAllowAgentWrites { get; set; }
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Empty = use the global setting.</summary>
    public List<string> PreferredAgents { get; set; } = [];
    /// <summary>Per-agent model and provider choices for this project; absent entries inherit global choices.</summary>
    public Dictionary<string, AgentOptions> AgentOptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Per-project confidence and consumption. A value set here wins over the global setting for this project only.</summary>
    public Dictionary<string, Trex.Core.Orchestration.AgentRoutingOverride> AgentRouting { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Team { get; set; } = "";
    public RoutingPreset? Routing { get; set; }
    /// <summary>Skill ids enabled for this project; null = all globally enabled skills.</summary>
    public List<string>? Skills { get; set; }
    /// <summary>Persistent manual composer skill choices for this project.</summary>
    public Dictionary<string, bool> SkillOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool? AllowWrites { get; set; }
    public bool AlwaysApproveSafeWorkspace { get; set; }
    public bool Trusted { get; set; }
    public bool CloudUseAcknowledged { get; set; }
    public List<string> IgnoredFolders { get; set; } = [];
    /// <summary>Extra instructions sent to every agent for this project.</summary>
    public string Instructions { get; set; } = "";
    /// <summary>Non-secret environment variables for agent processes in this project.</summary>
    public Dictionary<string, string> Environment { get; set; } = new();
    public DateTimeOffset LastOpened { get; set; }
    /// <summary>Unsent composer text, one entry per chat keyed by chat id: a draft never leaves the chat it was typed in.</summary>
    public Dictionary<string, string> Drafts { get; set; } = new();
    /// <summary>The chat a new, unsent conversation is holding, so a draft typed before the app closed comes back with it.</summary>
    public string DraftChatId { get; set; } = "";
    public string DraftQueueReason { get; set; } = "";
    /// <summary>Original paths attached to the unsent project draft; missing paths stay visible for recovery.</summary>
    public List<string> DraftAttachments { get; set; } = [];
    public string LastSessionId { get; set; } = "";
    public string ChatMode { get; set; } = "Auto";
}

/// <summary>Crash-recovery state, saved while the app runs.</summary>
public sealed class AppState
{
    /// <summary>Chats the person gave Full Access, by session id, with the folder it was given for ("" without a project).</summary>
    public Dictionary<string, string> ChatGrants { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Unsent composer text, one entry per chat keyed by chat id. A project keeps its own in its profile.</summary>
    public Dictionary<string, string> Drafts { get; set; } = new();
    /// <summary>The chat a new, unsent conversation is holding, so a draft typed before the app closed comes back with it.</summary>
    public string DraftChatId { get; set; } = "";
    public string DraftQueueReason { get; set; } = "";
    /// <summary>Original paths attached to the unsent projectless draft; missing paths stay visible for recovery.</summary>
    public List<string> DraftAttachments { get; set; } = [];
    public string Project { get; set; } = "";
    public List<string> SelectedAgents { get; set; } = [];
    /// <summary>Manual skill choices for conversations without a project.</summary>
    public Dictionary<string, bool> SkillOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Team { get; set; } = "";
    /// <summary>Session that was running when the app last stopped; offered for review, never restarted automatically.</summary>
    public string UnfinishedSession { get; set; } = "";
    /// <summary>Last open conversation without a project.</summary>
    public string LastChatSessionId { get; set; } = "";
    public string LastPage { get; set; } = "home";
    /// <summary>Composer mode (Auto, Ask, Plan, Build).</summary>
    public string ChatMode { get; set; } = "Auto";
    /// <summary>Home's conversation list is open.</summary>
    public bool HistoryOpen { get; set; }
    /// <summary>The last quiet update check that completed. A check that failed leaves this alone, so the next start tries again.</summary>
    public DateTimeOffset LastUpdateCheck { get; set; }
    /// <summary>Last collaboration graph view and category filters.</summary>
    public CollaborationGraphState CollaborationGraph { get; set; } = new();
    /// <summary>Bounded saved collaboration canvases keyed by opaque project/conversation identity hashes.</summary>
    public Dictionary<string, CollaborationGraphState> ConversationGraphs { get; set; } = new(StringComparer.Ordinal);
}

public sealed class CollaborationGraphState
{
    public bool HasNexusViewport { get; set; }
    /// <summary>The person closed the inspector; only their own press opens it again.</summary>
    public bool InspectorClosed { get; set; }
    public double NexusZoom { get; set; } = 1;
    public double NexusPanX { get; set; }
    public double NexusPanY { get; set; }
    public string NexusKindFilter { get; set; } = "All entities";
    public double Zoom { get; set; } = 1;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public bool ShowAgents { get; set; } = true;
    public bool ShowTasks { get; set; } = true;
    public bool ShowTools { get; set; } = true;
    public bool ShowArtifacts { get; set; } = true;
    /// <summary>Per-node user layout, stored as canvas coordinates and validated when restored.</summary>
    public Dictionary<string, GraphNodePosition> NodePositions { get; set; } = new(StringComparer.Ordinal);
    public bool UsesVerticalLayout { get; set; }
    public string Selected { get; set; } = "";
    public string DetailNode { get; set; } = "";
}

public sealed class GraphNodePosition
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}
