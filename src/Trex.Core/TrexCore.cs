using System.Runtime.InteropServices;
using System.Text;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Skills;
using Trex.Core.Updates;

namespace Trex.Core;

public sealed record RepairAction(string Area, string Status, string Detail);

/// <summary>
/// Composition root shared by the desktop app and the CLI: creates every
/// service once, runs startup checks, and builds requests from settings.
/// </summary>
public sealed class TrexCore : IAgentStatistics
{
    public Trex.Core.Downloads.DownloadManager Downloads { get; }
    private readonly Trex.Core.Downloads.AgentDownloads _agentDownloads;
    private readonly Dictionary<string, double> _medians = new(StringComparer.OrdinalIgnoreCase);

    public TrexCore(IPlatformService? platform = null, bool safeMode = false, bool releaseUpdatesEnabled = true)
    {
        Platform = platform ?? PlatformFactory.Create();
        SafeMode = safeMode;
        Log = new TrexLog(Platform.Paths.LogsRoot);
        Runtime.Background.Log ??= Log;
        Runner = new ProcessRunner(Platform, Log);
        SettingsStore = new SettingsStore(Platform.Paths, Log);
        Settings = SettingsStore.Load();
        Downloads = new(Platform.Paths.DataRoot, DownloadClient,
            new[] { Platform.Paths.CacheRoot, Platform.Paths.Updates });
        _agentDownloads = new(Downloads);
        ProductionTools = new(Platform, Downloads,
            platform is null && Platform.Os == OsKind.Windows ? PlatformFactory.ResolvePaths(null).DataRoot : null);
        Providers = new ProviderService(Platform, Log);
        Registry = AgentRegistry.CreateDefault(Platform, Runner, () => Settings.AgentOptions.GetValueOrDefault("ollama")?.Model, () => Settings.Providers, Providers);
        Registry.PersistedPath = id => AgentPaths().GetValueOrDefault(id);
        Registry.PathResolved += (id, path) => RememberAgentPath(id, path);
        Sessions = new SessionStore(Platform.Paths.Sessions, Log);
        Skills = new SkillManager(Platform, Log, safeMode, downloadManager: Downloads);
        Git = new GitService(Platform, Runner);
        // A session's snapshot reference is only there for its own undo: when the session goes, the reference goes too, or the repository grows
        // for good on the user's disk. Removing a reference never takes work with it - the snapshot commit's parent is HEAD and its tree is a
        // copy of files that are still on disk - so a failure here is logged and left rather than retried in the way.
        Sessions.Deleted = summary =>
        {
            if (summary.SnapshotRef.Length == 0 || summary.Project.Length == 0) return;
            _ = Task.Run(async () =>
            {
                try { await Git.DeleteSnapshotAsync(summary.Project, summary.SnapshotRef).ConfigureAwait(false); }
                catch (Exception ex) when (ex is Trex.Core.Projects.GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
                { Log?.Error("snapshot_cleanup_failed", ex, new { session = summary.Id }); }
            });
        };
        Discovery = new Discovery(Platform, Registry, Log);
        Updates = new UpdateService(Platform, Log, downloadManager: Downloads, releaseUpdatesEnabled: releaseUpdatesEnabled);
        Models = new ModelCatalog(Platform, Registry, Log, id => ProviderFor(id), Providers,
            id => Settings.Providers.FirstOrDefault(provider => provider.Id == id));
        Installer = new AgentInstaller(Platform, Runner, Log, Downloads);
        AgentUpdates = new AgentUpdates(Platform, Runner, Installer, Log);
        Attachments = new Trex.Core.Attachments.AttachmentService(Platform, Runner, Log);
        ConnectionChecks = new Trex.Core.Connections.ConnectionCheckStore(Platform);
        Teams = new Trex.Core.Teams.JobTeamService(Platform, Skills, Registry, () => Settings.EnabledAgents, () => Settings, ConnectionChecks, ProductionTools);
        var downloader = new Trex.Core.Connections.ArtifactDownloader(DownloadClient, Downloads);
        AutodeskBridge = new Trex.Core.Connections.AutodeskBridgeInstaller(Platform, downloader, Log);
        Connections = new Trex.Core.Connections.ConnectionService(Platform, Skills, Registry, () => Settings.EnabledAgents, () => Settings.PreferredEditor, ConnectionChecks, AutodeskBridge, ProductionTools);
        McpRegistry = new Trex.Core.Connections.McpRegistry(Log);
        Packages = new Trex.Core.Connections.ManagedPackages(Platform, Runner, Log, Downloads);
        Integrations = new Trex.Core.Integrations.IntegrationManager(Platform, Runner, () => Settings, () => SaveSettings(Settings), () => Skills);
        Graphify = new(Packages, Platform, Runner);
        SkillScanner = new(Packages, Runner);
        Dependencies = new Trex.Core.Connections.DependencyInstaller(Platform, downloader, Log, Downloads);
    }

    private static readonly HttpClient DownloadClient = CreateDownloadClient();

    private static HttpClient CreateDownloadClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Trex/" + TrexInfo.Version);
        return client;
    }

    /// <summary>Reviewed MCP packages T-Rex installed (pinned npm and PyPI versions in T-Rex's own folder).</summary>
    public Trex.Core.Connections.ManagedPackages Packages { get; }
    public Trex.Core.Integrations.IntegrationManager Integrations { get; }
    public Trex.Core.Connections.GraphifyExtension Graphify { get; }
    public ProductionTools ProductionTools { get; }
    public CiscoSkillScanner SkillScanner { get; }
    /// <summary>Installs Node.js and uv from their official downloads, for this user only.</summary>
    public Trex.Core.Connections.DependencyInstaller Dependencies { get; }
    /// <summary>Installs the prebuilt Autodesk AI Bridge and registers its Revit and AutoCAD plug-ins.</summary>
    public Trex.Core.Connections.AutodeskBridgeInstaller AutodeskBridge { get; }

    public IPlatformService Platform { get; }
    public bool SafeMode { get; }
    public TrexLog Log { get; }
    public ProcessRunner Runner { get; }
    private Trex.Core.Connections.McpProbe? _probe;
    /// <summary>Tests MCP servers with the MCP handshake (no tool is called).</summary>
    public Trex.Core.Connections.McpProbe McpProbe => _probe ??= new(Platform, Runner, Log);
    private Trex.Core.Connections.ComputerControlGuard? _computerControl;
    /// <summary>
    /// Stops the agents' hold on the mouse and keyboard. The take-over hotkey, Stop and turning Computer control off release it; a released guard
    /// ends the computer-control server's process tree and refuses further calls until the switch is turned back on.
    /// </summary>
    public Trex.Core.Connections.ComputerControlGuard ComputerControl => _computerControl ??= new(Log);

    /// <summary>Last "Test with agent" result per connection.</summary>
    public Trex.Core.Connections.ConnectionCheckStore ConnectionChecks { get; private set; } = null!;

    private Trex.Core.Connections.ConnectionTester? _tester;
    /// <summary>Tests a connection with a real agent run and one read-only tool call.</summary>
    public Trex.Core.Connections.ConnectionTester ConnectionTester => _tester ??= new(Platform, Skills, Registry, McpProbe, ConnectionChecks, Log);
    private Trex.Core.Connections.CliConnectionVerifier? _cliVerifier;
    public Trex.Core.Connections.CliConnectionVerifier CliConnections => _cliVerifier ??= new(Platform, Runner, Skills, ConnectionChecks);
    public SettingsStore SettingsStore { get; }
    public TrexSettings Settings { get; private set; }
    public AgentRegistry Registry { get; }
    public SessionStore Sessions { get; }
    public SkillManager Skills { get; }
    public GitService Git { get; }

    /// <summary>
    /// Removes snapshot references that belong to no session, over the projects the saved sessions know about. Called after the window is up:
    /// it reads Git and must never hold the window back.
    /// </summary>
    public Task<(int Removed, int Kept)> SweepSnapshots(CancellationToken cancellationToken = default) =>
        new SnapshotSweep(Sessions, Git, Log).RunAsync(cancellationToken);
    public Discovery Discovery { get; }
    public UpdateService Updates { get; }
    /// <summary>Model lists reported by each agent, cached.</summary>
    public ModelCatalog Models { get; }
    /// <summary>Installs agents through their official npm packages after the user confirms.</summary>
    public AgentInstaller Installer { get; }
    public AgentUpdates AgentUpdates { get; }
    public ProviderService Providers { get; }
    public Trex.Core.Attachments.AttachmentService Attachments { get; }
    /// <summary>Job teams: what each needs and what is ready on this computer.</summary>
    public Trex.Core.Teams.JobTeamService Teams { get; }
    /// <summary>Programs, services, agents and MCP servers: what is connected and the next step for each.</summary>
    public Trex.Core.Connections.ConnectionService Connections { get; }
    public Trex.Core.Connections.McpRegistry McpRegistry { get; }
    /// <summary>The running app's control bridge (side panel, browser, terminal, installers). Set by the desktop app; null in the command line.</summary>
    public Trex.Core.Connections.TrexControlBridge? ControlBridge { get; set; }
    private Memory.MemoryStore? _memory;
    /// <summary>Lazy local store; no database is opened unless memory is used.</summary>
    public Memory.MemoryStore Memory
    {
        get
        {
            if (_memory is not null) return _memory;
            _memory = new(Path.Combine(Platform.Paths.DataRoot, "memory", "memory.db"));
            if (Settings.MemoryEmbeddingBundle.Length > 0) _memory.ConfigureEmbeddingBundle(Settings.MemoryEmbeddingBundle);
            return _memory;
        }
    }

    /// <summary>The provider profile chosen for an agent, if the adapter supports providers.</summary>
    public ProviderProfile? ProviderFor(string agentId, ProjectProfile? profile = null)
    {
        if (Registry.Get(agentId) is not (CodexAdapter or ProviderAdapter)) return null;
        var id = (profile?.AgentOptions.GetValueOrDefault(agentId) ?? Settings.AgentOptions.GetValueOrDefault(agentId))?.ProviderId;
        if (string.IsNullOrEmpty(id) && Registry.Get(agentId) is ProviderAdapter) return Settings.Providers.FirstOrDefault();
        return Settings.Providers.FirstOrDefault(provider => provider.Id == id);
    }
    public List<string> StartupNotices { get; } = [];

    /// <summary>True when the profile folder sits under the running app or under a folder named releases. Settings kept there are lost with each new release.</summary>
    internal static bool ProfileInsideAppFolder(string dataRoot)
    {
        try
        {
            var root = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var app = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return root.StartsWith(app, comparison)
                || root.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Any(part => part.Equals("releases", comparison));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Fast startup work (no network, no agent processes). The UI can open right after.</summary>
    public void Start()
    {
        foreach (var folder in new[] { Platform.Paths.DataRoot, Platform.Paths.LogsRoot, Platform.Paths.CacheRoot, Platform.Paths.Sessions, Platform.Paths.Projects })
        {
            // Owner-only on Unix (0700): sessions, memory, settings backups, skill and install records and logs live under these folders.
            try { SecureFile.CreatePrivateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StartupNotices.Add($"T-Rex cannot write to {Redactor.RedactPaths(folder)}: {ex.Message}"); }
        }
        StartupNotices.AddRange(SettingsStore.LoadIssues);
        if (ProfileInsideAppFolder(Platform.Paths.DataRoot))
            StartupNotices.Add("Your T-Rex data folder is inside the app or releases folder, so a new release will not find your settings, tool locations or dismissed suggestions. "
                + "Remove the TREX_HOME setting to use the default folder in your user profile.");
        var state = SettingsStore.LoadState();
        var interrupted = Sessions.MarkInterrupted();
        if (interrupted.Count > 0)
        {
            // The chat is named on the screen it lands on, with what happened to its files and a way to open it
            // (finding 237), so no generic startup line repeats the same event without naming anything.
            state.UnfinishedSession = interrupted[0];
        }
        // A run that was going when T-Rex stopped is found from the sessions themselves (above), so no separate clean-exit flag is kept.
        SettingsStore.SaveState(state);
        // The fallback store is a private file, not an encrypted one: say so on every start while it is in use, not only in Settings.
        if (!Platform.SecureStore.IsOsProtected) StartupNotices.Add(Trex.Core.Platform.PlainFileSecureStore.Disclosure);
        if (SafeMode) StartupNotices.Add("Safe mode: third-party skills are off and only built-in adapters are used.");
        else
        {
            foreach (var id in Skills.ValidateInstalled())
                StartupNotices.Add($"The skill '{id}' was disabled because it failed during startup. See Skills for details.");
        }
        // Retention deletes history, so it runs on the user's own settings and says how many sessions it removed. After a damaged or unreadable
        // settings file the defaults are in use, and a default retention must not delete history the user never agreed to prune.
        if (SettingsStore.LoadedFromFile)
        {
            try
            {
                var removed = Sessions.ApplyRetention(Settings.Sessions.RetentionDays, Settings.Sessions.MaxSessions);
                if (removed > 0)
                    StartupNotices.Add($"{removed} old session{(removed == 1 ? "" : "s")} removed by the retention setting "
                        + $"({(Settings.Sessions.RetentionDays == 0 ? "keep forever" : "kept for " + Settings.Sessions.RetentionDays + " days")}, at most {Settings.Sessions.MaxSessions}).");
                if (Sessions.LastRetentionFailures > 0)
                    StartupNotices.Add($"{Sessions.LastRetentionFailures} expired session{(Sessions.LastRetentionFailures == 1 ? "" : "s")} could not be deleted. "
                        + "They stay in history and the next start tries again.");
            }
            catch (Exception ex)
            {
                // Cleanup must never stop T-Rex from starting.
                Log.Error("retention_failed", ex);
                StartupNotices.Add("Old sessions could not be cleaned up. Nothing was deleted; the next start tries again.");
            }
        }
        else if (SettingsStore.LoadIssues.Count > 0)
            StartupNotices.Add("Session cleanup was skipped because your settings could not be read. No saved session was deleted.");
        CleanTemp();
        LoadStatistics();
        // The path and the process id are part of the line because two copies of T-Rex can be running at once, and a file written by
        // the old one looks exactly like a file the new one failed to refresh. With this, one log line says which build is serving.
        Log.Write("app_start", new { version = TrexInfo.Version, build = TrexInfo.BuildId, os = Platform.RuntimeId, safe_mode = SafeMode,
            path = Environment.ProcessPath ?? "", app = AppContext.BaseDirectory, pid = Environment.ProcessId });
    }

    /// <summary>Stops every program T-Rex started and records the stop in the log. <paramref name="clean"/> is false when the app is crashing.</summary>
    public void Stop(bool clean = true)
    {
        Runner.StopAll();
        Log.Write("app_stop", new { clean });
    }

    public void SaveSettings(TrexSettings settings)
    {
        Settings = SettingsStore.Normalize(settings);
        SettingsStore.Save(Settings);
    }

    public void ReloadSettings() => Settings = SettingsStore.Load();

    private const string AgentPathsKey = "agent_paths", AgentVerifiedKey = "agent_verified";
    private readonly object _agentPathLock = new();

    private Dictionary<string, string> AgentPaths()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Settings.AdditionalData?.TryGetValue(AgentPathsKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Object)
            foreach (var item in value.EnumerateObject())
                if (item.Value.ValueKind == System.Text.Json.JsonValueKind.String && item.Value.GetString() is { Length: > 0 } path) result[item.Name] = path;
        return result;
    }

    /// <summary>Saves where an agent program was found (in the T-Rex settings folder) so the next launch finds it at once.</summary>
    public void RememberAgentPath(string id, string path)
    {
        lock (_agentPathLock)
        {
            var paths = AgentPaths();
            if (paths.TryGetValue(id, out var current) && string.Equals(current, path, StringComparison.OrdinalIgnoreCase)) return;
            paths[id] = path;
            Settings.AdditionalData ??= new();
            Settings.AdditionalData[AgentPathsKey] = System.Text.Json.JsonSerializer.SerializeToElement(paths);
            try { SettingsStore.Save(Settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("agent_path_save_failed", ex, new { agent = id }); }
        }
    }

    /// <summary>True when this agent was verified (signed in, models listed) on an earlier launch, so startup may check it without a click.</summary>
    public bool WasVerified(string id) =>
        Settings.AdditionalData?.TryGetValue(AgentVerifiedKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Array
        && value.EnumerateArray().Any(item => item.ValueKind == System.Text.Json.JsonValueKind.String && string.Equals(item.GetString(), id, StringComparison.OrdinalIgnoreCase));

    public void MarkVerified(string id)
    {
        lock (_agentPathLock)
        {
            if (WasVerified(id)) return;
            var ids = new List<string>();
            if (Settings.AdditionalData?.TryGetValue(AgentVerifiedKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Array)
                ids.AddRange(value.EnumerateArray().Where(item => item.ValueKind == System.Text.Json.JsonValueKind.String).Select(item => item.GetString()!));
            ids.Add(id);
            Settings.AdditionalData ??= new();
            Settings.AdditionalData[AgentVerifiedKey] = System.Text.Json.JsonSerializer.SerializeToElement(ids);
            try { SettingsStore.Save(Settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("agent_verified_save_failed", ex, new { agent = id }); }
        }
    }

    private void CleanTemp()
    {
        try
        {
            if (!Directory.Exists(Platform.Paths.Temp)) return;
            foreach (var entry in new DirectoryInfo(Platform.Paths.Temp).EnumerateFileSystemInfos())
            {
                if (entry.LastWriteTimeUtc > DateTime.UtcNow.AddHours(-12)) continue;
                if (entry is DirectoryInfo dir) dir.Delete(recursive: true); else entry.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------- teams

    /// <summary>Agents for a request: team (or enabled agents), limited to supported, installed agents.</summary>
    /// <param name="modelOverrides">Models chosen for one chat (agent id to model id). They replace the saved model of that agent for this request only.</param>
    public List<TeamMember> BuildMembers(ProjectProfile? profile = null, string? teamId = null, IReadOnlyCollection<string>? agentIds = null,
        IReadOnlyDictionary<string, string>? modelOverrides = null)
    {
        IEnumerable<string> ids = agentIds is { Count: > 0 } ? agentIds
            : (teamId ?? profile?.Team ?? Settings.ActiveTeam) is { Length: > 0 } team && Settings.Teams.FirstOrDefault(item => item.Id == team) is { Agents.Count: > 0 } found ? found.Agents
            : profile?.PreferredAgents is { Count: > 0 } preferred ? preferred
            : Settings.EnabledAgents;
        var members = new List<TeamMember>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Registry.Get(id) is not { } adapter) continue;
            if (!adapter.SupportedPlatforms.Contains(Platform.Os)) continue;
            var detection = Registry.DetectionForRun(adapter.Id);
            if (detection.Status is AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported) continue;
            var options = profile?.AgentOptions.GetValueOrDefault(adapter.Id) ?? Settings.AgentOptions.GetValueOrDefault(adapter.Id) ?? new AgentOptions();
            var canWrite = adapter.CanWriteFiles && options.AllowWrites && (profile?.AllowWrites ?? true) && Settings.Permissions.WriteProject;
            var selectedProvider = ProviderFor(adapter.Id, profile);
            var providerId = selectedProvider?.Id ?? options.ProviderId;
            var discovery = Models.Cached(adapter.Id, providerId, profile?.Path);
            var chosen = modelOverrides?.GetValueOrDefault(adapter.Id) is { Length: > 0 } perChat ? perChat : null;
            // A model picked for this chat that the catalog does not list is treated as an exact custom ID, like one typed under Advanced.
            var (model, disappeared) = chosen is null
                ? ModelSelection.Resolve(options.Model, options.CustomModel, discovery)
                : ModelSelection.Resolve(chosen, ModelSelection.Find(discovery?.Models ?? [], chosen) is null, discovery);
            var provider = Providers.Endpoint(selectedProvider);
            if (providerId.Length > 0 && provider is null && adapter.ModelSettings.SupportsCustomEndpoint)
            {
                var notice = adapter.Name + ": configured provider address is invalid. Repair the provider before using this agent; native/default service was not substituted.";
                if (!StartupNotices.Contains(notice)) StartupNotices.Add(notice);
                continue;
            }
            var support = adapter.ModelSettings;
            var member = new TeamMember(adapter, null, null, canWrite, PrivacyKind.Mixed)
            {
                Provider = provider,
                Temperature = support.SupportsTemperature ? options.Temperature : null,
                ContextWindow = support.SupportsContextWindowSelection ? options.ContextWindow : null,
            };
            var configured = ConfigureModel(member, options, discovery, providerId, model, disappeared);
            // A saved main model that the agent's catalog no longer lists (or cannot run) is replaced by the marked Backup Model
            // when that one is valid, so the agent stays usable instead of failing before its first call.
            if (configured.ModelConfigurationProblem.Length > 0 && chosen is null && options.BackupModel is { Length: > 0 } backup
                && !string.Equals(backup, model, StringComparison.Ordinal)
                && ModelSelection.Resolve(backup, false, discovery) is var (backupModel, backupMissing) && !backupMissing
                && ConfigureModel(member, options, discovery, providerId, backupModel, false) is { ModelConfigurationProblem.Length: 0 } replacement)
                configured = replacement;
            members.Add(configured);
        }
        return members;
    }

    /// <summary>
    /// The marked Backup Model of each agent, read from the same options that choose its main model: the project's own when it has them,
    /// otherwise the app's. A backup equal to the main model is ignored. The backup is tried before any other agent (see RequestEngine.CallAgentAsync).
    /// </summary>
    /// <summary>For each agent whose chosen model is a slow reasoning model, the fast model of the same family that its own catalog lists.</summary>
    internal Dictionary<string, string> QuickReplyModelsFor(IEnumerable<TeamMember> members, ProjectProfile? profile)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Settings.FastModelForSmallTalk) return result;
        foreach (var member in members)
        {
            if (member.Model is not { Length: > 0 } chosen) continue;
            var catalog = Models.Cached(member.Id, member.Provider?.Id ?? "", profile?.Path)?.Models;
            if (catalog is not null && QuickReplyModel.Pick(catalog, chosen) is { } fast && ConfigureModel(member with { Model = fast, Effort = null }, new AgentOptions(), null, member.Provider?.Id ?? "", fast).ModelConfigurationProblem.Length == 0)
                result[member.Id] = fast;
        }
        return result;
    }

    /// <summary>Checks every saved backup model against its agent's model list, so one that is gone is reported at startup.</summary>
    public void CheckBackupModels() => BackupModelsFor(null);

    internal Dictionary<string, string> BackupModelsFor(ProjectProfile? profile)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in Settings.AgentOptions.Keys.Concat(profile is null ? [] : profile.AgentOptions.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var options = profile?.AgentOptions.GetValueOrDefault(id) ?? Settings.AgentOptions.GetValueOrDefault(id);
            if (options is not { BackupModel.Length: > 0 } || string.Equals(options.BackupModel, options.Model, StringComparison.Ordinal)) continue;
            // A backup the agent's own model list no longer has would only fail again after the main model failed: it is not offered,
            // and the person is told once so the setting can be fixed.
            var providerId = ProviderFor(id, profile)?.Id ?? options.ProviderId;
            if (ModelSelection.Resolve(options.BackupModel, false, Models.Cached(id, providerId, profile?.Path)).Disappeared)
            {
                var notice = $"{Registry.Get(id)?.Name ?? id}: the backup model {options.BackupModel} is not in its model list any more, so it is not used. Choose another backup model in the agent's settings.";
                if (!StartupNotices.Contains(notice)) StartupNotices.Add(notice);
                continue;
            }
            result[id] = options.BackupModel;
        }
        return result;
    }

    private static TeamMember ConfigureModel(TeamMember member, AgentOptions options, ModelDiscovery? discovery,
        string providerId, string? model, bool disappeared = false)
    {
        var requestedEffort = options.GetEffort(providerId, model ?? "");
        var configured = ModelSelection.Configure(member.Adapter, model, requestedEffort, discovery?.Models ?? []);
        // Reasoning effort is available for every agent and model. A native setting is used when the agent and model offer one ("max" maps to
        // the agent's own top level, such as xhigh); otherwise the choice becomes a short depth instruction in the prompt.
        string? promptEffort = null;
        if (requestedEffort.Length > 0 && configured.Effort is null)
        {
            var catalog = discovery?.Models ?? [];
            var entry = ModelSelection.Find(catalog, model);
            var alias = requestedEffort == "max" && entry is not null && entry.Efforts.Contains("xhigh", StringComparer.Ordinal) ? "xhigh" : null;
            var retried = alias is null ? configured : ModelSelection.Configure(member.Adapter, model, alias, catalog);
            if (retried.Effort is not null) configured = retried;
            else if (ModelSelection.Configure(member.Adapter, model, "", catalog) is { Problem.Length: 0 } plain
                && requestedEffort is "low" or "medium" or "high" or "max" or "xhigh")
            {
                configured = plain;
                promptEffort = requestedEffort == "xhigh" ? "max" : requestedEffort;
            }
        }
        var selected = ModelSelection.Find(discovery?.Models ?? [], configured.Model);
        var problem = disappeared ? $"{member.Name} no longer offers {model}, the model you chose. Choose another model; T-Rex does not switch models for you."
            : configured.Problem;
        var catalogModels = discovery?.Models ?? [];
        var usesTools = member.Adapter is not OllamaAdapter || (configured.Model is { Length: > 0 }
            ? selected?.Tools != false
            : catalogModels.Count == 0 || catalogModels.Any(item => item.Location != PrivacyKind.Cloud && item.Tools != false));
        return member with
        {
            ModelUsesTools = usesTools,
            CanWrite = member.CanWrite && usesTools,
            Model = configured.Model,
            SelectedModel = model,
            Effort = configured.Effort,
            PromptEffort = promptEffort,
            Privacy = member.Provider is null ? member.Adapter.PrivacyFor(model) : member.Provider.Local ? PrivacyKind.Local : PrivacyKind.Cloud,
            VisionModel = selected?.Vision,
            ReportedContextWindow = selected?.ContextWindow,
            ReportedMaxOutputTokens = selected?.MaxOutputTokens,
            ModelConfigurationProblem = problem,
        };
    }

    /// <summary>Installed browser and computer-control tools, with the MCP server T-Rex would hand to agents.</summary>
    /// <summary>Tests shorten the silent-call limit; settings only allow whole minutes.</summary>
    internal TimeSpan? StallLimitOverride { get; set; }
    /// <summary>Tests shorten the delivery stall limit too; settings scale it from the silent-call limit (ten minutes becomes twenty-five).</summary>
    internal TimeSpan? DeliveryStallLimitOverride { get; set; }

    public IReadOnlyList<ToolServer> ToolServers() =>
        Skills.Installed().Where(skill => CapabilityRouting.KnownTools.ContainsKey(skill.Id)).Select(skill => new ToolServer(
            skill.Id, skill.Manifest.Name, CapabilityRouting.KnownTools[skill.Id],
            skill.Enabled && skill.DisabledReason.Length == 0 && !skill.PermissionChoices.Values.Any(choice => choice == PermissionChoice.Deny),
            WithOutputFolder(Skills.SpecFor(skill)))
        {
            AskFirst = skill.PermissionChoices.Values.Any(choice => choice == PermissionChoice.AskEachTime),
            WindowsOnly = skill.Manifest.SupportedPlatforms.Count > 0 && !skill.Manifest.SupportedPlatforms.Contains("macos") && !skill.Manifest.SupportedPlatforms.Contains("linux"),
        }).ToList();

    /// <summary>
    /// The browser tool saves screenshots and page snapshots; they go to T-Rex's
    /// temporary folder instead of the user's project (Playwright MCP --output-dir).
    /// </summary>
    private McpServerSpec? WithOutputFolder(McpServerSpec? spec)
    {
        if (spec is null || spec.SkillId != "playwright-mcp" || spec.Arguments.Contains("--output-dir")) return spec;
        var folder = Path.Combine(Platform.Paths.Temp, "browser-output");
        try { Directory.CreateDirectory(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return spec; }
        return spec with { Arguments = [.. spec.Arguments, "--output-dir", folder] };
    }

    public RoutingPreset RoutingFor(ProjectProfile? profile) => profile?.Routing ?? Settings.Routing;

    public Router Router() => new(Settings, this);

    /// <summary>
    /// Cloud services that would receive data for these members, for the privacy notice. The hosted search and fetch provider T-Rex adds itself is
    /// part of the list when the request can use it, so the terminal and the window say the same thing instead of one of them adding it alone.
    /// </summary>
    public static IReadOnlyList<string> CloudDestinations(IEnumerable<TeamMember> members, bool hostedResearch = false) =>
        members.Where(member => member.Privacy is PrivacyKind.Cloud or PrivacyKind.Mixed)
            .Select(member => member.Provider?.Name ?? member.Adapter.DataDestination(member.Model))
            .Concat(hostedResearch ? [ResearchCapability.Destination] : [])
            .Distinct().ToList();

    /// <summary>The same list for a classified request: the hosted provider counts exactly when T-Rex would add its server.</summary>
    public static IReadOnlyList<string> CloudDestinations(IEnumerable<TeamMember> members, RequestIntent intent, PermissionSettings permissions) =>
        CloudDestinations(members, ResearchCapability.WouldAdd(intent, permissions));

    /// <summary>
    /// Auto team mode: the keyword suggestion for the request and every team the planner may choose instead. The suggestion is the same one
    /// the desktop shows; the planner confirms or changes it after reading the request.
    /// </summary>
    private AutoTeamChoice? AutoTeamChoiceFor(ProjectProfile profile, string request)
    {
        if (!Trex.Core.Teams.AutoTeams.IsActive(Settings, profile)) return null;
        var catalog = Trex.Core.Teams.DepartmentCustomization.Catalog(Settings, profile).DistinctBy(team => team.Id, StringComparer.Ordinal).ToList();
        var selection = Trex.Core.Teams.AutoTeams.Select(request, id => catalog.Any(team => team.Id == id));
        return new(selection.TeamIds, catalog.ToDictionary(team => team.Id, team => new AutoTeamOption(team.Name, Trex.Core.Teams.JobTeamCatalog.Brief(team)), StringComparer.Ordinal));
    }

    /// <summary>Builds the engine for one request. The caller runs it and subscribes to its events.</summary>
    public RequestEngine CreateRequest(string project, string request, IEngineHost host, IReadOnlyList<TeamMember> members, ProjectProfile profile,
        IReadOnlyList<SkillContext> skills, IReadOnlyList<McpServerSpec> mcpServers, string previousContext = "", string continuedFrom = "", string clonedFrom = "", string teamName = "",
        IReadOnlyList<Trex.Core.Attachments.Attachment>? attachments = null, string teamBrief = "", ChatMode mode = ChatMode.Build,
        string localUrl = "", CapabilityPlan? capabilities = null, bool projectless = false, RequestIntent? intentOverride = null,
        DateTimeOffset? submittedAt = null, long? submissionStamp = null, bool inspectionOnly = false, Session? resumeSession = null,
        string savedBlenderScriptHash = "", Func<bool>? nativeWorkspaceAutonomy = null, Func<bool>? workspaceWriteAllowed = null,
        CapabilityCandidateSet? candidates = null, IReadOnlyList<SkillContext>? candidateSkills = null, IReadOnlyList<McpServerSpec>? candidateServers = null,
        IReadOnlySet<string>? candidatesNeedingConsent = null, IReadOnlyList<TeamMember>? spareMembers = null, IReadOnlySet<string>? skillsOffForRun = null,
        IReadOnlySet<string>? candidatesToInstall = null, Func<string, CancellationToken, Task<CandidateInstall?>>? installCandidateSkill = null, IReadOnlyDictionary<string, string>? candidateEndpoints = null,
        bool startInOneSession = false)
    {
        var preset = RoutingFor(profile);
        var router = new Router(Settings, this);
        var allowed = router.Filter(members, preset);
        if (inspectionOnly)
        {
            // Native providers differ: prompt-only prohibitions are not a write-safety boundary.
            allowed = allowed.Where(member => member.Adapter.CanEnforceReadOnly).ToList();
            if (allowed.Count == 0) throw new InvalidOperationException("Read-only recovery needs an adapter that enforces read-only execution. Select an available read-only model endpoint, Ollama, or a sandboxed adapter; Files and Changes remain available. Prompt-only restrictions do not qualify.");
        }
        if (allowed.Count == 0)
            throw new InvalidOperationException(preset == RoutingPreset.LocalOnly ? "Local only is selected, but no local agent (Ollama) is ready." : "No agent is ready. Open AI Team to enable or install one.");
        // Backup roles are not chosen as the starting Leader automatically while another planner exists:
        // the Backup Leader waits for promotion and the Backup Worker never leads.
        var reserved = OrchestrationRoles.EffectiveBackupWorkers(Settings).Prepend(OrchestrationRoles.EffectiveBackupLeader(Settings))
            .Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<TeamMember> LeaderPool(IReadOnlyList<TeamMember> pool) =>
            reserved.Count > 0 && pool.Any(member => !reserved.Contains(member.Id) && member.Adapter.Capabilities.Contains(Capability.Planning))
                ? pool.Where(member => !reserved.Contains(member.Id)).ToList() : pool;
        var leader = router.ChooseLeader(LeaderPool(allowed), preset, Settings.Leader)
            ?? throw new InvalidOperationException("None of the selected agents can plan a request.");
        var intent = intentOverride ?? RequestClassifier.Classify(request, mode, project, attachments is { Count: > 0 }, previousContext);
        if (attachments?.Any(item => item.Kind == Trex.Core.Attachments.AttachmentKind.Image) == true)
            intent = intent with { Needs = intent.Needs | NeededCapability.ImageInput, RequiresVisualInput = true };
        // Auto: the teams combined for this request are the request's department, so their approval level, local-first narrowing,
        // roles and quality gates apply exactly as they do for a team picked by hand.
        var department = Trex.Core.Teams.DepartmentCustomization.Resolve(Settings, profile)
            ?? Trex.Core.Teams.AutoTeams.Resolve(Settings, profile, request)?.Team;
        if (department?.Approval == Trex.Core.Teams.ApprovalLevel.ReadOnly) allowed = allowed.Select(member => member with { CanWrite = false }).ToList();
        if (department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst)
        {
            allowed = allowed.Where(member => member.Privacy == PrivacyKind.Local).ToList();
            if (allowed.Count == 0) throw new InvalidOperationException("This department requires a verified local agent/model destination. Configure a local model in Agents.");
        }
        var directDepartmentFiles = department is null || !Settings.Permissions.ReadFiles ? [] : Trex.Core.Teams.DepartmentExecution.ProveIsolatedTextTask(project, request, intent, profile.IgnoredFolders);
        var departmentRun = department is null ? null : Trex.Core.Teams.DepartmentExecution.Resolve(department, intent, taskDescription: request);
        if (departmentRun is { Shape: Trex.Core.Teams.ExecutionShape.Planned } && directDepartmentFiles.Count > 0)
            departmentRun = departmentRun with { Shape = Trex.Core.Teams.ExecutionShape.Direct, Roles = departmentRun.Roles.Where(role => role.Activation == Trex.Core.Teams.RoleActivation.Always).ToArray() };
        var roleMembers = new Dictionary<string, TeamMember>(StringComparer.Ordinal);
        foreach (var role in departmentRun?.Roles.Where(role => role.AgentId.Length > 0 || role.ModelId.Length > 0) ?? [])
        {
            foreach (var member in allowed.Where(member => role.AgentId.Length == 0 || member.Id == role.AgentId))
            {
                if (role.ModelId.Length == 0 || member.Model == role.ModelId || member.SelectedModel == role.ModelId) { roleMembers.Add(role.Id, member); break; }
                var optionsForRole = profile.AgentOptions.GetValueOrDefault(member.Id) ?? Settings.AgentOptions.GetValueOrDefault(member.Id) ?? new();
                var providerId = member.Provider?.Id ?? optionsForRole.ProviderId;
                var discovery = Models.Cached(member.Id, providerId, profile.Path);
                if (discovery?.Models.Any(model => model.Id == role.ModelId) != true) continue;
                var configured = ConfigureModel(member, optionsForRole, discovery, providerId, role.ModelId);
                if (member.Privacy == PrivacyKind.Local && configured.Privacy != PrivacyKind.Local
                    || member.Adapter is OpenCodeAdapter && member.Adapter.DataDestination(member.Model) != member.Adapter.DataDestination(configured.Model)
                    || router.Filter([configured], preset).Count == 0
                    || department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst && configured.Privacy != PrivacyKind.Local) continue;
                roleMembers.Add(role.Id, configured);
                break;
            }
            if (!roleMembers.ContainsKey(role.Id))
                throw new InvalidOperationException($"{role.Name}: pinned agent/model is unavailable in the selected agent pool. Refresh models or repair the pin in Teams.");
        }
        var pinnedLeader = roleMembers.GetValueOrDefault(departmentRun?.Shape == Trex.Core.Teams.ExecutionShape.Direct ? "executor" : "lead");
        leader = pinnedLeader ?? router.ChooseLeader(LeaderPool(allowed), preset, Settings.Leader, intent)
            ?? throw new InvalidOperationException("No compatible department lead is available.");
        if (intent.RequiresVisualInput && Trex.Core.Attachments.AttachmentService.ImageInput(leader.Adapter, leader.VisionModel)
            == Trex.Core.Attachments.ImageInputStatus.Unsupported)
            throw new InvalidOperationException("This route cannot receive the attached images. Your request and attachments remain in the composer. Change the selected agent or model to one with an image transport, then send again.");
        var effectivePermissions = Settings.Permissions;
        if (inspectionOnly)
        {
            // A recovery inspection is a request-local restriction, never a global permission change.
            mode = ChatMode.Ask;
            intent = new RequestIntent(RequestKind.Question, Settings.Permissions.ReadFiles ? NeededCapability.ReadProject : NeededCapability.None, "Read-only recovery inspection; write replay remains blocked.");
            allowed = allowed.Select(member => member with { CanWrite = false }).ToList();
            effectivePermissions = new PermissionSettings { ReadFiles = Settings.Permissions.ReadFiles, WriteProject = false,
                RunCommands = false, McpTools = false, Network = false, Browser = false, ComputerControl = false,
                ExternalCommunication = false, DestructiveActions = false };
            skills = []; mcpServers = []; capabilities = null;
        }
        var localFirst = !inspectionOnly && department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst;
        // The Local only preset makes the same promise as a local-first department: nothing leaves this computer. Request-local restriction only;
        // the user's global permission settings are never rewritten.
        var localOnlyRouting = !inspectionOnly && Settings.Routing == Trex.Core.Settings.RoutingPreset.LocalOnly;
        if (localFirst)
        {
            effectivePermissions = LocalOnlyPolicy.Narrow(Settings.Permissions);
            var localSkills = Skills.Installed().Where(skill => !skill.Manifest.Permissions.Contains(SkillPermission.Network)
                && !skill.Manifest.Permissions.Contains(SkillPermission.Github) && !skill.Manifest.Permissions.Contains(SkillPermission.Browser)).Select(skill => skill.Id).ToHashSet();
            skills = skills.Where(skill => localSkills.Contains(skill.Id)).ToArray();
            mcpServers = mcpServers.Where(server => !server.IsRemote && localSkills.Contains(server.SkillId)).ToArray();
            capabilities = null; // revalidate against the narrower request policy below
        }
        // Full Access (the user's grant, Auto or Manual) gives agents shell, project writes, tool servers, network, the control bridge and production
        // tools without further switches. Recovery inspection, Safe Mode and a local-first department keep their narrower request policy.
        var fullAccess = !inspectionOnly && !SafeMode && nativeWorkspaceAutonomy?.Invoke() == true
            && department?.Efficiency != Trex.Core.Teams.EfficiencyHint.LocalFirst;
        // The grant the rest of this request reads. A restricted request (recovery inspection, local-first department) never sees Full Access,
        // so the engine, the outside-read decision and production tools apply the same narrower policy computed above.
        var requestAutonomy = inspectionOnly || SafeMode || department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst ? null : nativeWorkspaceAutonomy;
        // Read live: Full Access turned on while the request runs reaches its very next call, not only the calls of a request that began with it.
        bool FullAccessNow() => !inspectionOnly && !SafeMode && department?.Efficiency != Trex.Core.Teams.EfficiencyHint.LocalFirst && nativeWorkspaceAutonomy?.Invoke() == true;
        var commandsApproved = fullAccess || Settings.Approvals.AllowCommands;
        if (fullAccess) effectivePermissions = Settings.Permissions.WithFullAccess();
        // Full Access grants network, so the Local only promise is applied after it: the request keeps its other grants and loses every way out.
        if (localOnlyRouting)
        {
            effectivePermissions = LocalOnlyPolicy.Narrow(effectivePermissions);
            mcpServers = [.. LocalOnlyPolicy.LocalServers(mcpServers)];
            capabilities = null;
        }
        // The same rule read again at each connected-tool call: a switch turned off, or Full Access revoked, during the request reaches its next call.
        var inspectionPermissions = effectivePermissions;
        PermissionSettings LivePermissions() =>
            inspectionOnly ? inspectionPermissions
            : localFirst || localOnlyRouting ? LocalOnlyPolicy.Narrow(Settings.Permissions)
            : FullAccessNow() ? Settings.Permissions.WithFullAccess() : Settings.Permissions;
        if (!projectless && !effectivePermissions.ReadFiles)
        {
            // "Read files" off reaches the agents: none of them reads the project in this request (RequestEngine starts them outside it).
            static TeamMember NoProjectReads(TeamMember member) => member with { ProjectReadsAllowed = false };
            allowed = allowed.Select(NoProjectReads).ToList();
            leader = NoProjectReads(leader);
            foreach (var role in roleMembers.Keys.ToList()) roleMembers[role] = NoProjectReads(roleMembers[role]);
            spareMembers = spareMembers?.Select(NoProjectReads).ToList();
        }
        var graphAccess = !projectless && !Skills.SafeMode && effectivePermissions.ReadFiles
            && profile.GraphifyEnabled && profile.GraphifyAgentAccess;
        // Servers T-Rex itself creates here are the only ones classified read-only, by object identity (see McpCallPolicy).
        var trustedServers = new List<TrustedMcpServer>();
        if (graphAccess && effectivePermissions.McpTools && Graphify.ServerFor(profile) is { } graphify
            && !mcpServers.Any(server => server.SkillId == GraphifyExtension.Id))
        {
            mcpServers = [.. mcpServers, graphify];
            // Graphify is a third-party program: only a tool T-Rex has reviewed as a read skips the per-call approval, and today none is listed.
            trustedServers.Add(new(graphify, GraphifyExtension.ReadOnlyTools));
        }
        // Free hosted search and fetch are T-Rex defaults, independent of project, Team, skill and agent.
        var beforeResearch = mcpServers.Count;
        mcpServers = ResearchCapability.AddDefault(intent, effectivePermissions, mcpServers);
        if (mcpServers.Count > beforeResearch) trustedServers.Add(new(mcpServers[^1], ResearchCapability.ReadOnlyTools));
        // A text-only team cannot read the project: its questions and plans are answered from the context T-Rex sends.
        capabilities ??= CapabilityRouting.Plan(intent, allowed, effectivePermissions, ToolServers(), Platform.Os == OsKind.Windows,
            hostOwnsFileWrites: false);
        var approval = Settings.Approvals.Mode;
        var canUndo = Settings.Approvals.SnapshotBeforeWrites && Git.IsRepository(project);
        var askBeforeWrites = approval switch
        {
            ApprovalMode.AskEveryTime => true,
            ApprovalMode.TrustSession => false,
            _ => Settings.Approvals.AskBeforeWrites && ApprovalRules.MustAsk(approval, ActionKind.WriteFiles, profile.Trusted, canUndo),
        };
        Memory.MemoryStore? memoryStore = null;
        Memory.MemoryGrant? memoryGrant = null;
        if (!projectless && profile.MemoryEnabled && Settings.Permissions.ReadFiles)
        {
            try
            {
                memoryStore = Memory;
                memoryGrant = new(Memory.Project(project).Id, ReadProject: true,
                    WriteProject: profile.MemoryAllowAgentWrites && !inspectionOnly, ReadGlobal: profile.MemoryReadGlobal,
                    ReadImports: profile.MemoryReadImports, ShareWithCloud: profile.MemoryShareWithCloud, ReadCode: profile.MemoryReadCode);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                memoryStore = null;
                Log.Error("memory_unavailable", ex);
                StartupNotices.Add("Memory unavailable. This request continues using current source without memory.");
            }
        }
        var registeredSkills = Skills.Installed().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        bool SkillPolicyAllows(string id) => id == GraphifyExtension.Id
            ? !SafeMode && effectivePermissions.ReadFiles && effectivePermissions.McpTools
                && Settings.Permissions.ReadFiles && Settings.Permissions.McpTools && Graphify.ServerFor(profile) is not null
            : !registeredSkills.TryGetValue(id, out var skill)
                || SkillManager.PolicyAllows(skill.Manifest, effectivePermissions, commandsApproved,
                    department?.Efficiency == Trex.Core.Teams.EfficiencyHint.LocalFirst)
                && SkillManager.PolicyAllows(skill.Manifest, fullAccess ? effectivePermissions : Settings.Permissions, commandsApproved);
        skills = skills.Where(skill => SkillPolicyAllows(skill.Id)).ToArray();
        candidateSkills = candidateSkills?.Where(skill => SkillPolicyAllows(skill.Id)).ToArray() ?? [];
        candidateServers = candidateServers?.Where(server => SkillPolicyAllows(server.SkillId)).ToArray() ?? [];
        mcpServers = mcpServers.Where(server => SkillPolicyAllows(server.SkillId)).ToArray();
        var productionAccess = !inspectionOnly && (intent.Kind == RequestKind.Build || fullAccess);
        var productionTools = productionAccess
            ? ProductionTools.AgentTools(profile)
                .Select(tool => ProductionTools.Resolve(tool.Tool, profile, effectivePermissions, allowed, SafeMode, commandsApproved, requestAutonomy?.Invoke() == true))
                .Where(tool => tool.Authorized && tool.Compatible).Select(tool => tool.Installation).ToArray() : [];
        var continued = !projectless && !SafeMode && continuedFrom.Length > 0 && clonedFrom.Length == 0
            && Sessions.Load(continuedFrom) is { Projectless: false } previous && SessionStore.SamePath(previous.Project, project)
            ? previous : null;
        var previousNativeConversation = continued is { Status: SessionStatus.Complete, Runs.Count: 1 }
            && continued.Runs[0].NativeConversationId.HasValue ? continued.Runs[0] : null;
        var controlScope = new ControlContext(project,
            () => ControlPermissions.For(Settings, SafeMode, FullAccessPolicy.For(FullAccessNow())), FullAccessNow);
        var options = new RequestOptions
        {
            SubmittedAt = submittedAt, SubmissionStamp = submissionStamp,
            Department = department, DepartmentRun = departmentRun, DepartmentDirectFiles = directDepartmentFiles, DepartmentRoleMembers = roleMembers,
            AutoTeams = AutoTeamChoiceFor(profile, request),
            MemoryStore = memoryStore, MemoryGrant = memoryGrant,
            ProjectGraph = graphAccess ? Graphify : null,
            ProductionToolContext = Trex.Core.Connections.ProductionTools.DescribeAgentTools(productionTools),
            ProductionTools = productionTools,
            ProductionRegistry = productionAccess ? ProductionTools : null,
            ProductionProfile = productionAccess ? profile : null,
            ProductionSafeMode = SafeMode,
            SavedBlenderScriptHash = savedBlenderScriptHash,
            ProductionRunner = productionAccess ? Runner : null,
            Intent = intent, ChosenMode = mode, ApprovalMode = approval, Permissions = effectivePermissions, LivePermissions = LivePermissions, Capabilities = capabilities, DataRoot = Platform.Paths.DataRoot,
            // Full Access belongs to the chat, with or without a project. A projectless chat runs in its own T-Rex workspace folder,
            // so it must reach the provider too (live: Antigravity denied `dir` there because the grant was dropped here).
            NativeWorkspaceAutonomy = requestAutonomy,
            ContinueWorkspaceMcp = !inspectionOnly && (resumeSession ?? continued) is { } prior
                && (prior.UsesWorkspaceMcp || RequestEngine.ExplicitWorkspaceMcp(prior.Request)),
            PreviousNativeConversation = previousNativeConversation,
            LocalUrl = localUrl, Recovery = Settings.Recovery,
            CandidateCapabilities = candidates ?? CapabilityCandidateSet.Empty, CandidateSkills = candidateSkills, CandidateMcpServers = candidateServers,
            CandidatesNeedingConsent = candidatesNeedingConsent ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            CandidatesToInstall = candidatesToInstall ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase), InstallCandidateSkill = installCandidateSkill,
            CandidateEndpoints = candidateEndpoints ?? new Dictionary<string, string>(),
            ValidateSkillsForDispatch = adapter =>
            {
                var valid = Skills.ForProvider(new(skills.Concat(candidateSkills).ToArray(), mcpServers.Concat(candidateServers).ToArray(), []), adapter);
                return valid.Instructions.Select(skill => skill.Id).Concat(valid.McpServers.Select(server => server.SkillId))
                    .Concat(mcpServers.Concat(candidateServers).Where(server => !registeredSkills.ContainsKey(server.SkillId)).Select(server => server.SkillId))
                    .Where(SkillPolicyAllows).ToHashSet();
            },
            Project = project, StorageRoot = Platform.Paths.DataRoot, Projectless = projectless, Request = request, Members = allowed, Leader = leader, Routing = preset,
            RoutingGuidance = router.Guidance(allowed, preset),
            // The project's value wins over the global one; both are already on the 10-step scale.
            Confidence = Settings.AgentOptions.Keys.ToDictionary(id => id, id => RoutingResolver.Resolve(Settings, profile, id).Confidence, StringComparer.OrdinalIgnoreCase),
            Consumption = Settings.AgentOptions.Keys.ToDictionary(id => id, id => RoutingResolver.Resolve(Settings, profile, id).Consumption, StringComparer.OrdinalIgnoreCase),
            Ledger = Ledger, SpareMembers = spareMembers ?? [],
            SubagentModels = Settings.AgentOptions.Where(pair => pair.Value.SubagentModel.Length > 0).ToDictionary(pair => pair.Key, pair => pair.Value.SubagentModel, StringComparer.OrdinalIgnoreCase),
            BackupModels = BackupModelsFor(profile),
            QuickReplyModels = QuickReplyModelsFor(allowed, profile),
            SubagentPolicies = Settings.AgentOptions.ToDictionary(pair => pair.Key, pair => new Trex.Core.Agents.SubagentPolicy(pair.Value.SubagentsEnabled, Math.Clamp(pair.Value.MaxSubagents, 0, 32)), StringComparer.OrdinalIgnoreCase),
            NativeAccess = NativeAccessLevels(),
            BackupAgent = OrchestrationRoles.EffectiveBackupLeader(Settings),
            BackupWorker = OrchestrationRoles.EffectiveBackupWorker(Settings),
            BackupWorkers = OrchestrationRoles.EffectiveBackupWorkers(Settings),
            Attachments = attachments ?? [], TeamBrief = department is null ? teamBrief : Trex.Core.Teams.JobTeamCatalog.Brief(department) + "\n" + departmentRun!.Brief,
            SkillAgents = Trex.Core.Skills.SkillProfiles.AgentsBySkill(Settings.AgentSkills),
            SkillProviderAgents = Skills.Installed().ToDictionary(skill => skill.Id,
                skill => (IReadOnlySet<string>)allowed.Where(member => skill.DisabledReason.Length == 0
                    && Trex.Core.Skills.SkillManager.ProviderCompatible(skill.Manifest, member.Adapter)).Select(member => member.Id).ToHashSet()),
            // The set is the caller's own, read at each dispatch: a skill switched off mid-run stops being given to agents from the next one on.
            SkillsOffForRun = skillsOffForRun ?? new HashSet<string>(),
            Team = teamName, Skills = skills, McpServers = mcpServers, TrustedReadOnlyServers = trustedServers, McpProbe = McpProbe, ComputerControl = ComputerControl, ProjectInstructions = profile.Instructions, IgnoredFolders = profile.IgnoredFolders,
            AskBeforeWrites = askBeforeWrites, ProjectWritesAllowed = profile.AllowWrites != false, AllowCommands = effectivePermissions.RunCommands && commandsApproved, InspectionOnly = inspectionOnly,
            AlwaysAllowedCommands = inspectionOnly ? [] : [.. Settings.Approvals.AlwaysAllowedCommands],
            CanWriteArtifacts = () => profile.AllowWrites != false && (FullAccessNow() || Settings.Permissions.WriteProject) && workspaceWriteAllowed?.Invoke() != false,
            CanUseWorkspaceMcp = () => !SafeMode && (FullAccessNow() || Settings.Permissions.McpTools && Settings.Permissions.ReadFiles),
            CanRunWorkspaceCommands = () => FullAccessNow() || Settings.Permissions.RunCommands && Settings.Approvals.AllowCommands,
            WorkspaceIoLimitBytes = (long)Math.Clamp(Settings.WorkspaceIoLimitMiB, 1, 32768) * 1024 * 1024,
            WorkspacePlatform = Platform,
            SnapshotBeforeWrites = Settings.Approvals.SnapshotBeforeWrites, MaxParallel = Settings.MaxParallelTasks,
            MaxRounds = 1 + Math.Clamp(Settings.ProgressReviewRounds, 0, 5),
            Budget = new()
            {
                MaximumInvocations = Math.Clamp(Math.Min(Settings.MaximumAgentInvocations, department?.MaximumInvocations ?? 100), 1, 100),
                MaximumElapsed = ExecutionLimitSettings.Limit(Settings.TimeLimits.ExecutionSeconds, Settings.MaximumExecutionMinutes, 30),
                MaximumPlanning = ExecutionLimitSettings.Limit(Settings.TimeLimits.PlanningSeconds, Settings.MaximumPlanningMinutes, 5),
                MaximumReview = ExecutionLimitSettings.Limit(Settings.TimeLimits.ReviewSeconds, Settings.MaximumReviewMinutes, 2),
            },
            AgentTimeout = ExecutionLimitSettings.AgentTimeout(Settings.TimeLimits.ExecutionSeconds, Settings.AgentTimeoutMinutes),
            ToolTimeout = ExecutionLimitSettings.Limit(Settings.TimeLimits.ToolSeconds),
            MonitorInactivity = Settings.TimeLimits.MonitorInactivity, AutomaticRecovery = Settings.TimeLimits.AutomaticRecovery,
            StallLimit = StallLimitOverride ?? (Settings.TimeLimits.StallMinutes > 0 ? TimeSpan.FromMinutes(Math.Clamp(Settings.TimeLimits.StallMinutes, 1, 720)) : Timeout.InfiniteTimeSpan),
            DeliveryStallLimit = DeliveryStallLimitOverride ?? (Settings.TimeLimits.StallMinutes > 0 ? TimeSpan.FromMinutes(Math.Clamp(Settings.TimeLimits.StallMinutes * 2.5, 2, 720)) : Timeout.InfiniteTimeSpan),
            PreviousContext = previousContext, ContinuedFrom = continuedFrom, ClonedFrom = clonedFrom,
            MaxAutoFallbacks = Settings.AutoFailover ? 2 : 0,
            // A request with narrower request-local permissions (inspection, local-first) never gets the bridge: the bridge reads only the user's settings.
            // The bridge's definition is this request's own: its calls resolve against this project and this request's Full Access, read live,
            // never against whatever project is on screen when the call arrives.
            ControlBridge = inspectionOnly || SafeMode ? null : ControlBridge?.Lease(controlScope),
            StartInOneSession = startInOneSession,
            ControlBridgeOpen = inspectionOnly || SafeMode ? null : ControlBridge?.Lease(controlScope, openOnly: true),
        };
        var created = new RequestEngine(options, Registry, host, Sessions, Git, Log, resumeSession);
        controlScope.SessionId = () => created.Session.Id;
        created.DownloadSize = (address, token) => Trex.Core.Downloads.AgentDownloads.SizeAsync(DownloadClient, address, token);
        created.CommandsChanged += () => _agentDownloads.Follow(created.Session.Id, created.Commands, created.StopCommand);
        return created;
    }

    // -------------------------------------------------------- statistics

    private void LoadStatistics()
    {
        try
        {
            var durations = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            foreach (var summary in Sessions.List().Take(40))
            {
                if (Sessions.Load(summary.Id) is not { } session) continue;
                foreach (var run in session.Runs.Where(run => run.Outcome == "Ok" && run.Seconds > 0))
                {
                    var id = Registry.Get(run.Agent)?.Id ?? run.Agent;
                    if (!durations.TryGetValue(id, out var list)) durations[id] = list = [];
                    list.Add(run.Seconds);
                }
            }
            foreach (var (id, list) in durations) { list.Sort(); _medians[id] = list[list.Count / 2]; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What this computer can do, with the space free on T-Rex's disk now. Tools are offered and judged by it.</summary>
    public ComputerProfile Computer => ComputerProfile.Read(Platform.Paths.DataRoot);

    /// <summary>
    /// The one install pipeline. The app sets <see cref="InstallPromptHandler"/>; without a handler every install that needs a decision is declined.
    /// </summary>
    public Trex.Core.Installs.InstallPipeline Installs => _installs ??= new(Path.Combine(Platform.Paths.DataRoot, "installs"),
        new HandlerPrompt(this), request => IsCatalogInstall(request));
    private Trex.Core.Installs.InstallPipeline? _installs;
    public Func<Trex.Core.Installs.InstallDialogModel, CancellationToken, Task<Trex.Core.Installs.InstallChoice>>? InstallPromptHandler { get; set; }

    private sealed class HandlerPrompt(TrexCore core) : Trex.Core.Installs.IInstallPrompt
    {
        public Task<Trex.Core.Installs.InstallChoice> AskAsync(Trex.Core.Installs.InstallDialogModel model, CancellationToken cancellationToken) =>
            core.InstallPromptHandler is { } handler ? handler(model, cancellationToken) : Task.FromResult(Trex.Core.Installs.InstallChoice.Deny);
    }

    /// <summary>True only for something inside T-Rex's own catalog. A request cannot claim it: the lookup is here.</summary>
    private bool IsCatalogInstall(Trex.Core.Installs.InstallRequest request) => request.Kind switch
    {
        Trex.Core.Installs.InstallKind.Skill => Skills.Everything().Any(skill => skill.Id.Equals(request.Id, StringComparison.OrdinalIgnoreCase)),
        Trex.Core.Installs.InstallKind.Integration => Trex.Core.Integrations.IntegrationCatalog.Get(request.Id) is not null,
        Trex.Core.Installs.InstallKind.ProductionTool => Trex.Core.Connections.ProductionTools.FindDefinition(request.Id) is not null,
        _ => false,
    };

    /// <summary>Measured counters and the last quota each provider reported. Persisted next to the settings.</summary>
    public AgentLedger Ledger => _ledger ??= new AgentLedger(Path.Combine(Platform.Paths.DataRoot, "agent-ledger.json"));

    private NativeAccessLedger? _accessLedger;
    /// <summary>Append-only record of access-level grants, revocations and refusals.</summary>
    public NativeAccessLedger AccessLedger => _accessLedger ??= new NativeAccessLedger(Path.Combine(Platform.Paths.DataRoot, "access-grants.jsonl"));

    /// <summary>The access level per agent for agents whose CLI supports one; Standard levels are left out.</summary>
    public IReadOnlyDictionary<string, NativeAccessLevel> NativeAccessLevels() =>
        Settings.AgentOptions.Where(pair => Trex.Core.Agents.NativeAccess.Supports(pair.Key) && pair.Value.NativeAccess != NativeAccessLevel.Standard)
            .ToDictionary(pair => pair.Key.ToLowerInvariant(), pair => pair.Value.NativeAccess, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sets an agent's access level after the user confirmed the exact flags (the caller shows <see cref="Trex.Core.Agents.NativeAccess.ConsentText"/>),
    /// saves it and records the grant or revocation with its time. Agents without a supported CLI stay at Standard.
    /// </summary>
    public void SetNativeAccess(string agentId, NativeAccessLevel level)
    {
        if (!Trex.Core.Agents.NativeAccess.Supports(agentId)) throw new ArgumentException("This agent has no access levels: " + agentId);
        var options = Settings.AgentOptions.TryGetValue(agentId, out var existing) ? existing : Settings.AgentOptions[agentId] = new AgentOptions();
        var previous = options.NativeAccess;
        if (previous == level) return;
        var now = DateTimeOffset.UtcNow;
        options.NativeAccess = level;
        options.NativeAccessGrantedAt = level == NativeAccessLevel.Standard ? null : now;
        SaveSettings(Settings);
        var contract = Trex.Core.Agents.NativeAccess.Contract(agentId, level);
        AccessLedger.Record(new NativeAccessEvent(agentId.ToLowerInvariant(), level, level == NativeAccessLevel.Standard ? "revoked" : "granted", contract.Flags, now,
            "previous level: " + Trex.Core.Agents.NativeAccess.LevelName(previous)));
        Log.Write("native_access_changed", new { agent = agentId, level = level.ToString(), previous = previous.ToString() });
    }
    private AgentLedger? _ledger;

    public double? MedianSeconds(string agentId) => _medians.TryGetValue(agentId, out var value) ? value : null;

    // --------------------------------------------------- diagnostics

    /// <summary>Plain-text diagnostics with secrets and the user name removed, ready to copy.</summary>
    public string DiagnosticsReport(DiscoveryResult? scan = null)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"T-Rex {TrexInfo.VersionLine}{(SafeMode ? " (safe mode)" : "")}");
        builder.AppendLine($"OS: {RuntimeInformation.OSDescription}");
        builder.AppendLine($"Architecture: {Platform.Architecture} ({Platform.RuntimeId}), .NET {Environment.Version}");
        builder.AppendLine($"Data folder: {Platform.Paths.DataRoot}");
        builder.AppendLine($"Logs: {Platform.Paths.LogsRoot}");
        builder.AppendLine($"Secure storage: {Platform.SecureStore.Mechanism}");
        builder.AppendLine();
        builder.AppendLine("Agents:");
        foreach (var adapter in Registry.Adapters)
        {
            var detection = Registry.LastDetection(adapter.Id) ?? Registry.Detect(adapter.Id);
            var health = Registry.Health(adapter.Id);
            // Words, not codes, and no cooldown note for an agent that is switched off: the line already says disabled, and
            // repeating a reason for every agent made the list read as a wall of problems.
            var enabled = Settings.EnabledAgents.Contains(adapter.Id);
            builder.AppendLine($"  {adapter.Name,-12} {AgentStatusText.Label(detection.Status),-22} {detection.Version,-12} {(enabled ? "enabled" : "disabled")}{(!enabled || health.Healthy ? "" : " cooldown: " + health.Reason)}");
            if (detection.Reason.Length > 0) builder.AppendLine("               " + detection.Reason);
        }
        if (scan is not null)
        {
            builder.AppendLine();
            builder.AppendLine("Other tools found:");
            foreach (var item in scan.Items.Where(item => !item.HasAdapter && item.Status is AgentStatus.DetectedUnsupported or AgentStatus.Available))
                builder.AppendLine($"  {item.Name} {item.Version} ({item.StatusLabel})");
        }
        builder.AppendLine();
        builder.AppendLine("Skills:");
        var installed = Skills.Installed();
        if (installed.Count == 0) builder.AppendLine("  none installed");
        foreach (var skill in installed)
            builder.AppendLine($"  {skill.Id,-28} {skill.Manifest.Version,-10} {(skill.Enabled ? "enabled" : "disabled")} {SkillText.Trust(skill.Manifest.Trust)} {skill.DisabledReason}");
        builder.AppendLine();
        builder.AppendLine("Storage:");
        builder.AppendLine($"  Sessions: {Sessions.List().Count} (retention {(Settings.Sessions.RetentionDays == 0 ? "forever" : Settings.Sessions.RetentionDays + " days")})");
        builder.AppendLine($"  Settings schema: {Settings.SchemaVersion}");
        foreach (var issue in SettingsStore.LoadIssues) builder.AppendLine("  Issue: " + issue);
        builder.AppendLine($"  Free disk space: {FreeSpace(Platform.Paths.DataRoot)}");
        builder.AppendLine();
        builder.AppendLine($"Updates: automatic check {(Settings.CheckForUpdates ? "on" : "off")}; signed releases required");
        return Redactor.ForSharing(builder.ToString());
    }

    private static string FreeSpace(string path)
    {
        try { return $"{new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace / 1024 / 1024 / 1024} GB"; }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return "unknown"; }
    }

    // --------------------------------------------------------- repair

    /// <summary>
    /// Fixes what T-Rex owns: folders, damaged settings, the session index,
    /// invalid skills, stale caches and agent cooldowns. Never installs,
    /// changes or removes external agents.
    /// </summary>
    public IReadOnlyList<RepairAction> Repair()
    {
        var actions = new List<RepairAction>();
        foreach (var folder in new[] { Platform.Paths.DataRoot, Platform.Paths.LogsRoot, Platform.Paths.CacheRoot, Platform.Paths.Sessions, Platform.Paths.Projects, Platform.Paths.Skills })
        {
            try
            {
                var existed = Directory.Exists(folder);
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, ".trex-write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                if (!existed) actions.Add(new("Folders", "FIXED", $"Created {Redactor.RedactPaths(folder)}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                actions.Add(new("Folders", "FAILED", $"{Redactor.RedactPaths(folder)} is not writable: {ex.Message}"));
            }
        }
        var store = new SettingsStore(Platform.Paths, Log);
        var settings = store.Load();
        actions.Add(store.LoadIssues.Count > 0 ? new("Settings", "FIXED", string.Join(" ", store.LoadIssues)) : new("Settings", "OK", "Settings are valid."));
        SaveSettings(settings);
        var sessions = Sessions.RebuildIndex();
        actions.Add(new("Sessions", "OK", $"Session index rebuilt ({sessions.Count} sessions)."));
        var disabled = Skills.ValidateInstalled();
        actions.Add(disabled.Count > 0 ? new("Skills", "FIXED", "Disabled broken skills: " + string.Join(", ", disabled)) : new("Skills", "OK", $"{Skills.Installed().Count} installed skills are valid."));
        foreach (var file in Directory.GetFiles(Platform.Paths.Skills, "*.old-*", SearchOption.TopDirectoryOnly)) File.Delete(file);
        foreach (var dir in Directory.GetDirectories(Platform.Paths.Skills, "*.old-*")) { Directory.Delete(dir, recursive: true); actions.Add(new("Skills", "FIXED", "Removed a leftover update folder.")); }
        try
        {
            if (File.Exists(Platform.Paths.Scan)) File.Delete(Platform.Paths.Scan);
            if (Directory.Exists(Platform.Paths.Temp)) Directory.Delete(Platform.Paths.Temp, recursive: true);
            actions.Add(new("Cache", "FIXED", "Cleared the scan cache and temporary files."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { actions.Add(new("Cache", "WARN", ex.Message)); }
        Registry.ResetHealth();
        foreach (var adapter in Registry.Adapters)
        {
            var detection = Registry.Detect(adapter.Id);
            actions.Add(new("Agents", detection.Status is AgentStatus.NotInstalled ? "INFO" : "OK", $"{adapter.Name}: {AgentStatusText.Label(detection.Status)}. T-Rex does not install or change agents."));
        }
        Log.Write("repair", new { actions = actions.Count });
        return actions;
    }
}
