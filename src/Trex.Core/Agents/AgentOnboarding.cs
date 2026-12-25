using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>What the user sees for one agent: installation and sign-in combined.</summary>
public enum AgentReadiness
{
    InstalledReady,
    InstalledAuthRequired,
    InstalledBroken,
    NotInstalled,
    PlatformUnsupported,
    DetectedUnsupported,
    /// <summary>Installed; the version or sign-in check has not finished yet.</summary>
    Checking,
    /// <summary>Installed and checked; the provider was never asked about the account, so no sign-in state is known.</summary>
    SignInNotChecked,
    InstalledUnverified,
}

public enum AuthState
{
    /// <summary>T-Rex cannot tell without using the agent (no status command, no reliable marker).</summary>
    Unknown,
    SignedIn,
    SignedOut,
    /// <summary>The agent needs no account (for example local Ollama models).</summary>
    NotRequired,
    /// <summary>Signed in, but the provider refused this account, tier or client when the agent last ran. Signing in again does not help.</summary>
    Unusable,
}

/// <summary>
/// Result of a sign-in check. <see cref="Identity"/> is minimal and only what the
/// agent itself prints (for example "Logged in using ChatGPT"); never a token.
/// </summary>
public sealed record AuthCheck(AuthState State, string Detail = "", string Identity = "", bool Confirmed = true)
{
    // Confirmed is false when SignedIn rests only on files or variables the agent left behind. Those show that
    // a sign-in exists, not that the provider accepts this account, so the agent is not called ready until a run succeeds.
    public static readonly AuthCheck Unknown = new(AuthState.Unknown);
}

public enum InstallMethod
{
    /// <summary>The vendor publishes the agent as an npm package: T-Rex can run the install after the user confirms.</summary>
    Npm,
    /// <summary>The vendor's installer is a script, app or store package: T-Rex shows the official instructions.</summary>
    Manual,
}

/// <summary>
/// How an agent is installed and signed in, from the vendor's official
/// documentation. T-Rex never downloads installers from anywhere else.
/// </summary>
public sealed record AgentSetupInfo
{
    public InstallMethod Method { get; init; } = InstallMethod.Manual;
    /// <summary>npm package (only for <see cref="InstallMethod.Npm"/>).</summary>
    public string? NpmPackage { get; init; }
    /// <summary>The vendor's installation page.</summary>
    public required string OfficialUrl { get; init; }
    /// <summary>The vendor's documented commands per system, shown for manual installs.</summary>
    public IReadOnlyDictionary<OsKind, string> ManualCommands { get; init; } = new Dictionary<OsKind, string>();
    public string WhatGetsInstalled { get; init; } = "";
    public string SizeHint { get; init; } = "";
    public string AdminNote { get; init; } = "No administrator rights needed.";
    public bool RequiresRestart { get; init; }
    public string AccountNote { get; init; } = "";
    /// <summary>Arguments for the agent's own sign-in command, run in a visible terminal. Null when there is none.</summary>
    public IReadOnlyList<string>? LoginArguments { get; init; }
    /// <summary>Arguments of the agent's own update command. Null when it has none; an npm package is then installed again.</summary>
    public IReadOnlyList<string>? UpdateArguments { get; init; }
    public string LoginInstructions { get; init; } = "";
    public string LoginDocsUrl { get; init; } = "";
    public bool CanInstall => Method == InstallMethod.Npm && NpmPackage is { Length: > 0 };
    public bool CanSignIn => LoginArguments is not null;
}

public enum ModelDiscoveryStatus { Ok, Empty, Unavailable, Failed, NotReady, AuthenticationRequired, Offline }

/// <summary>A model exactly as the agent or runtime describes it. Unknown fields stay null.</summary>
public sealed record ModelInfo
{
    public required string Id { get; init; }
    public string DisplayName { get; init; } = "";
    /// <summary>Exact provider label when it differs from the model family's display name.</summary>
    public string? ProviderDisplayName { get; init; }
    /// <summary>The exact model an alias stands for now ("opus" is claude-opus-5-6 today), when the agent says so. The agent accepts both.</summary>
    public string? ResolvedId { get; init; }
    /// <summary>When the model first appeared in a list that was already known. Null for the models of the very first list.</summary>
    public DateTimeOffset? NewSince { get; init; }
    /// <summary>True for some days after a model joined the agent's list.</summary>
    [JsonIgnore]
    public bool IsNew => NewSince is { } since && DateTimeOffset.UtcNow - since < NewFor;
    internal static readonly TimeSpan NewFor = TimeSpan.FromDays(7);
    public string Provider { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public long? ContextWindow { get; init; }
    public long? MaxOutputTokens { get; init; }
    public PrivacyKind Location { get; init; } = PrivacyKind.Cloud;
    /// <summary>Only when the agent itself marks the model as its default or recommended choice.</summary>
    public bool Recommended { get; init; }
    public string Availability { get; init; } = "Available";
    public string? CostHint { get; init; }
    public string? SpeedHint { get; init; }
    /// <summary>Reasoning efforts the agent reports for this model.</summary>
    public IReadOnlyList<string> Efforts { get; init; } = [];
    /// <summary>Catalog-backed grouping key for providers that expose effort as distinct model IDs.</summary>
    public string? ReasoningFamilyId { get; init; }
    public string? DefaultEffort { get; init; }
    public string EffortLabel { get; init; } = "Reasoning effort";
    /// <summary>True/false only when the agent or runtime reports it; null = not reported.</summary>
    public bool? Vision { get; init; }
    public bool? Tools { get; init; }
    public bool? Reasoning { get; init; }
    /// <summary>"Name (id)", or just the id when the name only repeats it (for example "provider/name").</summary>
    public string Label => DisplayName.Length > 0 && DisplayName != Id && !Id.EndsWith("/" + DisplayName, StringComparison.Ordinal) ? $"{DisplayName} ({Id})" : Id;

    /// <summary>Short facts for the model picker, only from reported data.</summary>
    public string Facts
    {
        get
        {
            var facts = new List<string>();
            if (Location == PrivacyKind.Local) facts.Add("local");
            if (CostHint is { Length: > 0 } cost && cost != "Local") facts.Add(cost);
            if (Vision == true) facts.Add("sees images");
            if (Tools == true) facts.Add("tools");
            if (Reasoning == true || Efforts.Count > 0) facts.Add("reasoning");
            if (ContextWindow is { } context) facts.Add($"{context / 1000:N0}k context");
            if (MaxOutputTokens is > 0 and var output) facts.Add($"{output:N0} max output tokens");
            return string.Join(" · ", facts);
        }
    }
}

public sealed record ModelDiscovery(ModelDiscoveryStatus Status, IReadOnlyList<ModelInfo> Models, string Message, string Source, DateTimeOffset RetrievedAt)
{
    public static ModelDiscovery Unavailable(string message) => new(ModelDiscoveryStatus.Unavailable, [], message, "", DateTimeOffset.UtcNow);
    public static ModelDiscovery Failed(string message, string source = "") => new(ModelDiscoveryStatus.Failed, [], message, source, DateTimeOffset.UtcNow);
    public static ModelDiscovery AuthenticationRequired(string message, string source) => new(ModelDiscoveryStatus.AuthenticationRequired, [], message, source, DateTimeOffset.UtcNow);
    public static ModelDiscovery Offline(string message, string source) => new(ModelDiscoveryStatus.Offline, [], message, source, DateTimeOffset.UtcNow);
    internal static ModelDiscovery CliFailure(ProcessResult result, string agent, string source)
    {
        var diagnostics = result.Stderr + "\n" + result.Stdout + "\n" + result.ErrorMessage;
        bool Matches(string pattern) => System.Text.RegularExpressions.Regex.IsMatch(diagnostics, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        if (Matches(@"\b(unauthorized|not logged in|not signed in|authentication required|invalid api key|missing api key|login required)\b"))
            return AuthenticationRequired($"Sign in to {agent} or repair its provider credentials.", source);
        if (result.Outcome == ProcessOutcome.TimedOut || Matches(@"\b(ECONNREFUSED|ENOTFOUND|ETIMEDOUT|connection refused|network is unreachable|service unavailable|server is offline)\b"))
            return Offline($"{agent}'s model service could not be reached.", source);
        return Failed($"{agent} could not read its model catalog ({result.Outcome}, exit {result.ExitCode?.ToString() ?? "unknown"}).", source);
    }
    public bool IsLastKnown { get; init; }
    [JsonIgnore]
    public bool IsCached { get; init; }
    public DateTimeOffset? LastKnownAt { get; init; }
    /// <summary>Version of the agent that produced the list; a new version makes the list stale.</summary>
    public string AgentVersion { get; init; } = "";
    /// <summary>The agent's program file (path, size, write time) that produced the list; an update in place makes the list stale.</summary>
    public string AgentStamp { get; init; } = "";
    public int CatalogRevision { get; init; }
    /// <summary>One plain line about the list itself, for example that the installed agent is too old for the newest models.</summary>
    public string Notice { get; init; } = "";
    public static ModelDiscovery From(IReadOnlyList<ModelInfo> models, string source, string emptyMessage) =>
        new(models.Count > 0 ? ModelDiscoveryStatus.Ok : ModelDiscoveryStatus.Empty, models, models.Count > 0 ? "" : emptyMessage, source, DateTimeOffset.UtcNow);
}

public static class AgentReadinessText
{
    public static AgentReadiness From(AgentStatus status, AuthCheck? auth) => status switch
    {
        AgentStatus.NotInstalled => AgentReadiness.NotInstalled,
        AgentStatus.PlatformUnsupported => AgentReadiness.PlatformUnsupported,
        AgentStatus.DetectedUnsupported => AgentReadiness.DetectedUnsupported,
        // Nothing configured yet is a setup path, not a failure: the card offers the way to add a provider.
        AgentStatus.SetupNeeded => AgentReadiness.NotInstalled,
        AgentStatus.Broken => AgentReadiness.InstalledBroken,
        AgentStatus.AuthRequired => AgentReadiness.InstalledAuthRequired,
        AgentStatus.Supported or AgentStatus.Available when auth?.State == AuthState.Unusable => AgentReadiness.InstalledBroken,
        AgentStatus.Supported when auth?.State == AuthState.SignedOut => AgentReadiness.InstalledAuthRequired,
        AgentStatus.Supported when auth is { State: AuthState.SignedIn, Confirmed: false } => AgentReadiness.InstalledUnverified,
        AgentStatus.Supported when auth?.State is AuthState.SignedIn or AuthState.NotRequired => AgentReadiness.InstalledReady,
        AgentStatus.Supported => AgentReadiness.InstalledUnverified,
        AgentStatus.Available when auth?.State == AuthState.SignedOut => AgentReadiness.InstalledAuthRequired,
        _ => AgentReadiness.Checking,
    };

    public static string Code(AgentReadiness readiness) => readiness switch
    {
        AgentReadiness.InstalledReady => "INSTALLED_READY",
        AgentReadiness.InstalledAuthRequired => "INSTALLED_AUTH_REQUIRED",
        AgentReadiness.InstalledBroken => "INSTALLED_BROKEN",
        AgentReadiness.NotInstalled => "NOT_INSTALLED",
        AgentReadiness.PlatformUnsupported => "PLATFORM_UNSUPPORTED",
        AgentReadiness.DetectedUnsupported => "DETECTED_UNSUPPORTED",
        AgentReadiness.InstalledUnverified => "INSTALLED_UNVERIFIED",
        AgentReadiness.SignInNotChecked => "SIGN_IN_NOT_CHECKED",
        _ => "CHECKING",
    };

    public static string Label(AgentReadiness readiness) => readiness switch
    {
        AgentReadiness.InstalledReady => "Ready",
        AgentReadiness.InstalledAuthRequired => "Sign-in required",
        AgentReadiness.InstalledBroken => "Not working",
        AgentReadiness.NotInstalled => "Not installed",
        AgentReadiness.PlatformUnsupported => "Not available on this system",
        AgentReadiness.DetectedUnsupported => "Detected, cannot drive",
        AgentReadiness.InstalledUnverified => "Installed · verification needed",
        AgentReadiness.SignInNotChecked => "Sign-in not checked",
        _ => "Checking...",
    };

    public static string Auth(AuthCheck? auth) => auth?.State switch
    {
        AuthState.SignedIn when !auth.Confirmed => "Sign-in found · confirmed after the first successful request",
        AuthState.SignedIn => "Signed in",
        AuthState.SignedOut => "Sign-in required",
        AuthState.NotRequired => "No account needed",
        AuthState.Unusable => "Account cannot use this agent",
        _ => "Sign-in not checked",
    };
}

/// <summary>Preserves the saved model and flags confirmed removals without silently selecting another destination.</summary>
public static class ModelSelection
{
    /// <summary>The list's entry for a model ID: the exact row, otherwise the alias that stands for this exact model today.</summary>
    public static ModelInfo? Find(IReadOnlyList<ModelInfo> catalog, string? id) => string.IsNullOrEmpty(id) ? null
        : catalog.FirstOrDefault(item => item.Id == id) ?? catalog.FirstOrDefault(item => item.ResolvedId == id);

    public static (string? Model, string? Effort, string Problem) Configure(IAgentAdapter adapter, string? model, string? effort,
        IReadOnlyList<ModelInfo> catalog)
    {
        var invalid = InvocationProblem(adapter, model, effort, resolved: false);
        if (invalid.Length > 0) return (model, null, invalid);
        if (string.IsNullOrEmpty(effort)) return (model, null, "");
        if (adapter is AntigravityAdapter)
        {
            var entry = catalog.FirstOrDefault(item => item.Id == model);
            if (entry?.DefaultEffort == effort || entry is null && model!.EndsWith("-" + effort, StringComparison.Ordinal))
                return (model, effort, "");
            if (entry is { ReasoningFamilyId: { } family } && entry.Efforts.Contains(effort, StringComparer.Ordinal))
            {
                var sibling = catalog.FirstOrDefault(item => item.ReasoningFamilyId == family && item.DisplayName == entry.DisplayName
                    && item.DefaultEffort == effort);
                if (sibling is not null) return (sibling.Id, effort, "");
            }
        }
        else if (Find(catalog, model)?.Efforts.Contains(effort, StringComparer.Ordinal) == true)
            return (model, effort, "");
        return (model, null, $"Refresh {adapter.Name}'s models and choose an effort offered for {model}, or clear the effort to use the model default.");
    }

    internal static string InvocationProblem(IAgentAdapter adapter, string? model, string? effort, bool resolved = true)
    {
        if (!string.IsNullOrEmpty(model) && adapter is (AntigravityAdapter or CodexAdapter or ClaudeCodeAdapter or OpenCodeAdapter)
            && (adapter is OpenCodeAdapter ? !ModelName.IsValidRoute(model) || model.IndexOf('/') <= 0 || model.EndsWith('/') : !ModelName.IsValid(model)))
            return $"Choose a valid {adapter.Name} model ID or use Auto.";
        if (string.IsNullOrEmpty(effort)) return "";
        if (string.IsNullOrEmpty(model)) return "Choose an explicit model before setting reasoning effort, or clear the effort to use Auto.";
        if (adapter is OpenCodeAdapter ? !ModelName.IsSafeKey(effort) : !adapter.ModelSettings.ReasoningEfforts.Contains(effort, StringComparer.Ordinal))
            return $"{adapter.Name} cannot use the saved reasoning setting. Choose a supported setting or use the model default.";
        if (resolved && adapter is AntigravityAdapter && !model.EndsWith("-" + effort, StringComparison.Ordinal))
            return "Antigravity requires the exact variant ID for this effort. Choose a matching variant or use the selected model's default.";
        return "";
    }

    internal static AgentRunResult ConfigurationError(string reason) => new()
    {
        Outcome = RunOutcome.Failed, Reason = "Adapter configuration error. " + reason, FallbackEligible = true,
        FailureStage = "Adapter configuration", Failure = new(AgentAvailabilityState.AdapterConfigurationError, "model_configuration"),
    };

    /// <param name="saved">The user's saved model id ("" = Auto).</param>
    /// <param name="custom">True when the user typed the id under Advanced; such ids are never replaced.</param>
    public static (string? Model, bool Disappeared) Resolve(string saved, bool custom, ModelDiscovery? discovery)
    {
        if (saved.Length == 0) return (null, false);
        if (custom || discovery is not { Status: ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty }) return (saved, false);
        return (saved, Find(discovery.Models, saved) is null);
    }
}

/// <summary>
/// Remembers model lists per agent (in memory and in the cache folder) so the
/// interface never asks an agent on every repaint. Lists expire after
/// <see cref="Lifetime"/>; <see cref="RefreshAsync"/> with force asks again.
/// Vendors add models without a new version of their program (Claude Code's list comes from the account), so a version or file
/// change makes a list stale but its absence proves nothing: starting T-Rex and opening a model list ask again after a much shorter age.
/// </summary>
public sealed class ModelCatalog(IPlatformService platform, AgentRegistry registry, TrexLog? log = null,
    Func<string, ProviderProfile?>? providerFor = null, ProviderService? providers = null, Func<string, ProviderProfile?>? providerById = null)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(3);
    /// <summary>At T-Rex's start (and a scan) a list older than this is asked for again in the background.</summary>
    public static readonly TimeSpan StartAge = TimeSpan.FromMinutes(10);
    /// <summary>When a model list is opened, one older than this is shown at once and asked for again.</summary>
    public static readonly TimeSpan OpenAge = TimeSpan.FromMinutes(1);
    private const int AntigravityCatalogRevision = 2;
    private readonly ConcurrentDictionary<string, ModelDiscovery> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);

    private ProviderProfile? ResolveProvider(string id, string? providerId) => providerId switch
    {
        null => providerFor?.Invoke(id),
        "" => null,
        _ => providerById?.Invoke(providerId) ?? (providerFor?.Invoke(id) is { } current && current.Id == providerId ? current : null),
    };

    /// <summary>Screens ask for a list many times a second; whether a project has OpenCode settings is looked up at most every few seconds.</summary>
    private static readonly ConcurrentDictionary<string, (long At, bool Own)> _ownConfig = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The project whose own OpenCode settings the list depends on; null for every project that has none, which all share one list.</summary>
    public static string? NativeProject(string id, string? path)
    {
        if (id != "opencode" || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        var now = Environment.TickCount64;
        if (!_ownConfig.TryGetValue(path, out var known) || now - known.At > 5_000)
            _ownConfig[path] = known = (now, Directory.Exists(path) && OpenCodeAdapter.HasOwnConfig(path));
        return known.Own ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : null;
    }

    private static string Key(string id, ProviderProfile? provider, string? requested, string? project)
    {
        if (provider is null && string.IsNullOrEmpty(requested) && project is null) return id;
        var fingerprint = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{provider?.Id ?? requested}\n{provider?.BaseUrl}\n{provider?.Local}\n{provider?.NeedsKey}\n{project}"));
        return id + "@" + Convert.ToHexString(fingerprint)[..24];
    }
    private string FileFor(string key) => Path.Combine(platform.Paths.CacheRoot, "models", key + ".json");

    private ModelDiscovery? Load(string key)
    {
        try
        {
            var stored = Json.ReadFile<ModelDiscovery>(FileFor(key)) is { } value ? value with { IsCached = true } : null;
            return key == "antigravity" && stored is not null
                ? stored with { Models = AntigravityAdapter.AnnotateVariants(stored.Models) } : stored;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        { log?.Error("model_cache_invalid", ex); return null; }
    }

    /// <summary>Keys with no stored list, so screens that ask many times a second do not touch the disk each time.</summary>
    private readonly ConcurrentDictionary<string, long> _missing = new(StringComparer.OrdinalIgnoreCase);

    private ModelDiscovery? CachedKey(string key)
    {
        if (_cache.TryGetValue(key, out var discovery)) return discovery;
        if (_missing.TryGetValue(key, out var at) && Environment.TickCount64 - at < 30_000) return null;
        if (Load(key) is { } stored) { _missing.TryRemove(key, out _); return _cache.GetOrAdd(key, stored); }
        _missing[key] = Environment.TickCount64;
        return null;
    }

    public ModelDiscovery? Cached(string id, string? providerId = null, string? projectPath = null) =>
        CachedKey(Key(id, ResolveProvider(id, providerId), providerId, NativeProject(id, projectPath)));

    /// <param name="maxAge">A shorter age than <see cref="Lifetime"/> for a caller about to show the list.</param>
    public bool IsStale(string id, string? providerId = null, string? projectPath = null, TimeSpan? maxAge = null) =>
        Stale(id, Cached(id, providerId, projectPath), maxAge);

    /// <summary>The program file an agent's list came from; empty when it cannot be read.</summary>
    private static string Stamp(string? path)
    {
        try
        {
            return path is { Length: > 0 } && new FileInfo(path) is { Exists: true } file
                ? $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
    }

    private bool Stale(string id, ModelDiscovery? cached, TimeSpan? maxAge) => cached is null || cached.IsLastKnown
        || cached.Status is not (ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty or ModelDiscoveryStatus.Unavailable)
        || id == "antigravity" && cached.Source == "agy models" && cached.CatalogRevision != AntigravityCatalogRevision
        || DateTimeOffset.UtcNow - cached.RetrievedAt > (maxAge ?? Lifetime)
        || registry.LastDetection(id) is { } detection
            && (detection.Version.Length > 0 && cached.AgentVersion.Length > 0 && detection.Version != cached.AgentVersion
                || cached.AgentStamp.Length > 0 && Stamp(detection.Path) is { Length: > 0 } stamp && stamp != cached.AgentStamp);

    public async Task<ModelDiscovery> RefreshAsync(string id, bool force, CancellationToken cancellationToken, string? providerId = null,
        string? projectPath = null, TimeSpan? maxAge = null)
    {
        var asked = DateTimeOffset.UtcNow;
        var adapter = registry.Get(id) ?? throw new ArgumentException($"Unknown agent '{id}'.");
        var provider = ResolveProvider(adapter.Id, providerId);
        var project = NativeProject(adapter.Id, projectPath);
        var key = Key(adapter.Id, provider, providerId, project);
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cached = CachedKey(key);
            // Another caller's refresh ended while this one waited its turn: that answer is as new as the one asked for.
            if (cached is { IsCached: false, IsLastKnown: false, Status: ModelDiscoveryStatus.Ok } && cached.RetrievedAt >= asked) return cached;
            var detection = registry.DetectionForRun(adapter.Id);
            if (!force && !Stale(adapter.Id, cached, maxAge)) return cached!;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            ModelDiscovery discovery;
            try
            {
                if (provider is not null && providers is not null)
                    discovery = await providers.ListModelsAsync(provider, cancellationToken).ConfigureAwait(false);
                else if (!string.IsNullOrEmpty(providerId))
                    discovery = ModelDiscovery.Failed("This provider is no longer configured. Select or repair a provider.");
                else if (detection.Path is null && adapter is not OllamaAdapter)
                    discovery = new(ModelDiscoveryStatus.NotReady, [], $"{adapter.Name} is not installed.", "", DateTimeOffset.UtcNow);
                else if (adapter is OpenCodeAdapter openCode)
                    // OpenCode 1 answers with the list it saved unless it is told to refresh, so every request for a new list says so.
                    discovery = await openCode.DiscoverModelsAsync(detection, refresh: true, cancellationToken, project).ConfigureAwait(false);
                else
                    discovery = await adapter.GetModelsAsync(detection, cancellationToken).ConfigureAwait(false);
                discovery = MarkNew(discovery with { AgentVersion = detection.Version, AgentStamp = Stamp(detection.Path) }, cached, DateTimeOffset.UtcNow);
                if (adapter is AntigravityAdapter && provider is null && discovery.Status == ModelDiscoveryStatus.Ok)
                    discovery = discovery with { CatalogRevision = AntigravityCatalogRevision };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Error("model_discovery_failed", ex, new { agent = adapter.Id });
                discovery = ModelDiscovery.Failed($"T-Rex could not read {adapter.Name}'s models: {Redactor.Redact(ex.Message)}");
            }
            cancellationToken.ThrowIfCancellationRequested();
            log?.Write("model_discovery_timing", new { agent = adapter.Id, status = discovery.Status.ToString(),
                elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds });
            if (adapter is OpenCodeAdapter && discovery.Status == ModelDiscoveryStatus.Empty
                && (cached ?? Load(key)) is { Models.Count: > 0 } lastOpenCode)
                discovery = PreserveModels(discovery, lastOpenCode);
            else if (discovery.Status is ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty or ModelDiscoveryStatus.Unavailable)
            {
                try { Json.WriteFile(FileFor(key), discovery); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("model_cache_write_failed", ex); }
            }
            else discovery = PreserveModels(discovery, cached ?? Load(key));
            _missing.TryRemove(key, out _);
            return _cache[key] = discovery;
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Dates the models that joined a list T-Rex already knew. A model counts by what it is, not by its row: an alias that moved to a new
    /// version is new, and a version that only got a row of its own is not.
    /// </summary>
    internal static ModelDiscovery MarkNew(ModelDiscovery fresh, ModelDiscovery? previous, DateTimeOffset now)
    {
        if (fresh.Status != ModelDiscoveryStatus.Ok || previous is not { Models.Count: > 0 }) return fresh;
        static string Exact(ModelInfo model) => model.ResolvedId ?? model.Id;
        var known = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        foreach (var model in previous.Models) { known.TryAdd(Exact(model), model.NewSince); known.TryAdd(model.Id, model.NewSince); }
        // A list saved before T-Rex kept the exact model behind an alias still names the version ("Opus 5.5").
        var byName = previous.Models.All(model => model.ResolvedId is null)
            ? previous.Models.Where(model => model.DisplayName.Length > 0).Select(model => model.DisplayName).ToHashSet(StringComparer.Ordinal) : [];
        DateTimeOffset? Since(ModelInfo model) => model.ResolvedId is { } resolved && resolved != model.Id
            ? known.TryGetValue(resolved, out var since) ? since : byName.Contains(model.DisplayName) ? null : now
            : known.TryGetValue(model.Id, out var own) ? own : byName.Contains(model.DisplayName) && fresh.Models.Any(item => item.ResolvedId is not null) ? null : now;
        var marked = fresh.Models.Select(model => model with { NewSince = Since(model) }).ToArray();
        // Most of a long list arriving at once is a newly connected service or a list that came back, not news about each model.
        return marked.Length >= 10 && marked.Count(model => model.NewSince == now) * 2 > marked.Length ? fresh : fresh with { Models = marked };
    }

    private static ModelDiscovery PreserveModels(ModelDiscovery failure, ModelDiscovery? previous) => previous is { Models.Count: > 0 }
        ? failure with { Models = previous.Models, IsLastKnown = true, LastKnownAt = previous.LastKnownAt ?? previous.RetrievedAt }
        : failure;

    public ModelDiscovery RecordFailure(string id, string message, string? providerId = null, string? projectPath = null)
    {
        var key = Key(id, ResolveProvider(id, providerId), providerId, NativeProject(id, projectPath));
        return _cache[key] = PreserveModels(ModelDiscovery.Failed(message), CachedKey(key));
    }

    public void Forget(string id, string? providerId = null, string? projectPath = null)
    {
        var key = Key(id, ResolveProvider(id, providerId), providerId, NativeProject(id, projectPath));
        _cache.TryRemove(key, out _);
        try { File.Delete(FileFor(key)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}


public sealed record AgentInstallPlan(bool Possible, string Reason, string? NpmPath, AgentSetupInfo Setup);

/// <summary>
/// Installs agents only through the vendor's npm package, with the exact
/// package name from the adapter, after the user confirmed. Everything else is
/// a manual install with the vendor's own instructions.
/// </summary>
public sealed class AgentInstaller(IPlatformService platform, ProcessRunner runner, TrexLog? log = null, DownloadManager? downloadManager = null)
{
    public const string NodeDownloadUrl = "https://nodejs.org/en/download";

    public AgentInstallPlan Plan(IAgentAdapter adapter)
    {
        var setup = adapter.Setup;
        if (!adapter.SupportedPlatforms.Contains(platform.Os)) return new(false, $"{adapter.Name} is not available for this system.", null, setup);
        if (!setup.CanInstall) return new(false, "This agent is installed with the vendor's own installer. Follow the official instructions.", null, setup);
        var npm = platform.FindExecutable("npm");
        if (npm is null) return new(false, "Node.js (which includes npm) is needed first. Install it from nodejs.org, then try again.", null, setup);
        return new(true, "", npm, setup);
    }

    public async Task<(bool Success, string Message)> InstallAsync(IAgentAdapter adapter, CancellationToken cancellationToken)
    {
        var plan = Plan(adapter);
        if (!plan.Possible || plan.NpmPath is null) return (false, plan.Reason);
        log?.Write("agent_install_started", new { agent = adapter.Id, package = plan.Setup.NpmPackage });
        DownloadManager.ExternalDownloadOperation? operation = null;
        try
        {
            if (downloadManager is not null)
            {
                var prefix = await ReadGlobalNpmPrefixAsync(plan.NpmPath, cancellationToken).ConfigureAwait(false);
                var destination = prefix is null ? "Global npm destination unknown (npm prefix --global unavailable)" : "Global npm prefix: " + prefix;
                var source = new UriBuilder(plan.Setup.OfficialUrl) { Fragment = "" }.Uri;
                var installId = $"agent-install-{adapter.Id}";
                var group = new DownloadGroup(installId, adapter.Name, "Agent package installation", IsOwner: true);
                operation = downloadManager.RegisterExternalOperation(
                    installId, adapter.Name, "Global npm package installation",
                    adapter.Name, source, null, destination, cancellationToken, group);
            }

            var result = await runner.RunAsync(new ProcessRequest
            {
                FileName = plan.NpmPath,
                Arguments = ["install", "--global", plan.Setup.NpmPackage!],
                WorkingDirectory = platform.Paths.DataRoot.EnsureDirectory(),
                Timeout = TimeSpan.FromMinutes(10),
                MaxCaptureChars = 64 * 1024,
                Label = $"Install {adapter.Name}",
                OnStdoutLine = line => operation?.ReportProgress(line),
                OnStderrLine = line => operation?.ReportProgress(line),
            }, operation?.CancellationToken ?? cancellationToken).ConfigureAwait(false);
        var output = result.Stdout + "\n" + result.Stderr;
        log?.Write("agent_install_finished", new { agent = adapter.Id, outcome = result.Outcome.ToString(), exit = result.ExitCode });
        if (result.Succeeded)
        {
            operation?.Complete(installed: true);
            return (true, $"{adapter.Name} was installed.");
        }
        if (result.Outcome == ProcessOutcome.Cancelled)
        {
            operation?.Cancelled();
            return (false, $"Installation of {adapter.Name} was canceled.");
        }
        operation?.Fail(result.ErrorMessage.Length > 0 ? result.ErrorMessage : output);
        if (output.Contains("EACCES", StringComparison.OrdinalIgnoreCase) || output.Contains("permission denied", StringComparison.OrdinalIgnoreCase))
            return (false, "npm needs administrator rights on this computer (Node.js was installed system-wide). Install it yourself with the official command: npm install -g " + plan.Setup.NpmPackage);
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(text => text.Contains("ERR", StringComparison.Ordinal)) ?? result.ErrorMessage;
        return (false, $"npm could not install {adapter.Name}: {Redactor.Redact(line)}");
        }
        catch (OperationCanceledException)
        {
            operation?.Cancelled();
            return (false, $"Installation of {adapter.Name} was canceled.");
        }
        catch (Exception ex)
        {
            operation?.Fail(ex.Message);
            throw;
        }
    }

    private async Task<string?> ReadGlobalNpmPrefixAsync(string npmPath, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = npmPath,
            Arguments = ["prefix", "--global"],
            WorkingDirectory = platform.Paths.DataRoot.EnsureDirectory(),
            Timeout = TimeSpan.FromSeconds(20),
            MaxCaptureChars = 8192,
            Label = "Read global npm destination",
        }, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded || result.OutputTruncated) return null;
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 1 && lines[0].Length <= 4096 ? lines[0] : null;
    }
}
