using System.Collections.Concurrent;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

public sealed record AgentHealth(bool Healthy, string Reason, DateTimeOffset? RetryAfter, bool RequiresSignIn = false);

/// <summary>
/// The set of adapters, their last detection and their health for this app
/// session. Two failures in a row (or one start/sign-in failure) mark an agent
/// unavailable for a cooldown so requests stop sending work to it.
/// </summary>
public sealed class AgentRegistry
{
    private readonly IPlatformService _platform;
    private readonly ConcurrentDictionary<string, AgentDetection> _detections = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The program file as it was when its health check passed: a later detection keeps Supported only while it is unchanged.</summary>
    private readonly ConcurrentDictionary<string, InstallFingerprint> _supportedInstall = new(StringComparer.OrdinalIgnoreCase);

    private sealed record InstallFingerprint(string Path, long Length, DateTime WrittenUtc, string Version)
    {
        public static InstallFingerprint? Of(string? path, string version)
        {
            if (path is not { Length: > 0 }) return null;
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? new(path, file.Length, file.LastWriteTimeUtc, version) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
        }
    }
    private readonly ConcurrentDictionary<string, (int Streak, AgentHealth Health)> _health = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _recovery = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProviderFailure> _availability = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _activeRuns = new(StringComparer.OrdinalIgnoreCase);
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(5);
    /// <summary>When a provider reports a rate or usage limit without a reset time, T-Rex checks the agent again after this interval.</summary>
    public static readonly TimeSpan LimitRecheck = TimeSpan.FromMinutes(15);

    public AgentRegistry(IPlatformService platform, IEnumerable<IAgentAdapter> adapters)
    {
        _platform = platform;
        Adapters = adapters.ToList();
    }

    public static AgentRegistry CreateDefault(IPlatformService platform, ProcessRunner runner, Func<string?>? ollamaModel = null,
        Func<IReadOnlyList<ProviderProfile>>? providerProfiles = null, ProviderService? providerService = null) =>
        new(platform, [
            new CodexAdapter(runner, platform),
            new AntigravityAdapter(runner, platform),
            new ClaudeCodeAdapter(runner, platform),
            new GeminiCliAdapter(runner, platform),
            new OpenCodeAdapter(runner, platform),
            new HermesAdapter(runner, platform),
            new ProviderAdapter(providerProfiles ?? (() => []), providerService ?? new ProviderService(platform)),
            new OllamaAdapter(ollamaModel),
        ]);

    public IReadOnlyList<IAgentAdapter> Adapters { get; }

    public ProviderFailure Availability(string id)
    {
        if (_activeRuns.GetValueOrDefault(id) > 0) return new(AgentAvailabilityState.Busy);
        if (_availability.TryGetValue(id, out var signal)) return signal;
        return new(LastDetection(id)?.Status switch
        {
            AgentStatus.Supported => AgentAvailabilityState.Healthy,
            AgentStatus.AuthRequired => AgentAvailabilityState.AuthenticationRequired,
            AgentStatus.NotInstalled => AgentAvailabilityState.Disconnected,
            AgentStatus.PlatformUnsupported or AgentStatus.DetectedUnsupported => AgentAvailabilityState.UnsupportedCapability,
            _ => AgentAvailabilityState.Unknown,
        });
    }

    public void BeginRun(string id) => _activeRuns.AddOrUpdate(id, 1, (_, current) => current + 1);

    public bool HasSuccessfulRun(string id) => _availability.TryGetValue(id, out var signal)
        && signal.State == AgentAvailabilityState.Healthy;

    public void RegisterRunResult(string id, AgentRunResult result)
    {
        _activeRuns.AddOrUpdate(id, 0, (_, current) => Math.Max(0, current - 1));
        var signal = AgentAvailability.FromResult(result);
        if (result.Outcome == RunOutcome.Cancelled) return;
        if (signal is { State: AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted, RetryAfter: null })
            signal = signal with { RetryAfter = DateTimeOffset.UtcNow + LimitRecheck };
        // A configuration or permission failure says nothing about the provider's health, so it does not start a cooldown,
        // but it replaces an earlier Healthy signal: readiness and the passive sign-in check must not keep trusting that run.
        // It never replaces a limit that is still running or a sign-in requirement from another run of the same agent.
        if (signal.State is AgentAvailabilityState.AdapterConfigurationError or AgentAvailabilityState.PermissionBlocked)
        {
            _availability.AddOrUpdate(id, signal, (_, current) => current switch
            {
                { State: AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted, RetryAfter: { } retryAt } when retryAt > DateTimeOffset.UtcNow => current,
                { State: AgentAvailabilityState.AuthenticationRequired } => current,
                _ => signal,
            });
            return;
        }
        _availability[id] = signal;
        RegisterResult(id, result.Success, result.Reason,
            immediate: signal.State is AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted
                or AgentAvailabilityState.AuthenticationRequired or AgentAvailabilityState.Disconnected or AgentAvailabilityState.TemporarilyUnavailable,
            authRequired: signal.State == AgentAvailabilityState.AuthenticationRequired);
        if (signal.State is AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted)
            _health[id] = (1, new AgentHealth(false, result.Reason, signal.RetryAfter));
    }

    public IAgentAdapter? Get(string? idOrName) => idOrName is null ? null : Adapters.FirstOrDefault(adapter =>
        adapter.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase) || adapter.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The program path remembered for an agent from an earlier launch (saved in the T-Rex settings), or null.</summary>
    public Func<string, string?>? PersistedPath { get; set; }

    /// <summary>Raised when detection finds an agent at a path that differs from the remembered one, so the path can be saved.</summary>
    public event Action<string, string>? PathResolved;

    public AgentDetection Detect(string id)
    {
        var adapter = Get(id) ?? throw new ArgumentException($"Unknown agent '{id}'.");
        var detection = adapter.Detect(_platform);
        if (detection.Path is null && detection.Status == AgentStatus.NotInstalled && PersistedPath?.Invoke(adapter.Id) is { Length: > 0 } remembered && File.Exists(remembered))
        {
            // PATH was not ready (a fresh login, a GUI launch) but the program is where it was last time: use it, never ask for Re-detect.
            detection = detection with { Status = AgentStatus.Available, Path = remembered, Reason = "", Version = ToolLocator.ReadVersion(remembered) };
        }
        else if (detection.Path is { Length: > 0 } found && !string.Equals(PersistedPath?.Invoke(adapter.Id), found, StringComparison.OrdinalIgnoreCase))
            PathResolved?.Invoke(adapter.Id, found);
        // Keep a successful health result only while the fresh detection finds the same program unchanged (same file size, write time and
        // reported version) and reports no problem of its own. An install changed or broken in place is detected afresh, so its status is
        // re-evaluated (the next health check runs) instead of repeating the old Supported status and reason.
        if (_detections.TryGetValue(adapter.Id, out var previous) && previous.Path == detection.Path && previous.Status == AgentStatus.Supported
            && detection.Status == AgentStatus.Available && _supportedInstall.TryGetValue(adapter.Id, out var known)
            && known == InstallFingerprint.Of(detection.Path, detection.Version))
            detection = detection with { Status = previous.Status, Version = previous.Version.Length > 0 ? previous.Version : detection.Version, Reason = previous.Reason };
        _detections[adapter.Id] = detection;
        _detectedAt[adapter.Id] = DateTimeOffset.UtcNow;
        return detection;
    }

    public async Task<AgentDetection> CheckHealthAsync(string id, CancellationToken cancellationToken)
    {
        var adapter = Get(id) ?? throw new ArgumentException($"Unknown agent '{id}'.");
        var detection = adapter.Detect(_platform);
        var installed = InstallFingerprint.Of(detection.Path, detection.Version);
        if (detection.Status == AgentStatus.Available)
        {
            try { detection = await adapter.CheckHealthAsync(detection, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                detection = detection with { Status = AgentStatus.Broken, Reason = $"{adapter.Name} health check failed: {ex.Message}" };
            }
        }
        _detections[adapter.Id] = detection;
        _detectedAt[adapter.Id] = DateTimeOffset.UtcNow;
        if (detection.Status == AgentStatus.Supported && installed is not null) _supportedInstall[adapter.Id] = installed;
        else _supportedInstall.TryRemove(adapter.Id, out _);
        if (detection.Status == AgentStatus.Supported && Availability(adapter.Id).State is not (AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted)
            && (!_health.TryGetValue(adapter.Id, out var prior) || !prior.Health.RequiresSignIn))
            _health.TryRemove(adapter.Id, out _);
        else if (detection.Status is AgentStatus.AuthRequired or AgentStatus.Broken)
            // The check found a problem: record it, so routing and "recently failed" agree with the detection.
            RegisterResult(adapter.Id, false, UnhealthyReason(adapter, detection), immediate: true, authRequired: detection.Status == AgentStatus.AuthRequired);
        return detection;
    }

    /// <summary>Recheck a failed process before the next request, without requiring a manual Reconnect click.</summary>
    public async Task<AgentHealth> EnsureHealthyAsync(string id, CancellationToken cancellationToken)
    {
        var health = Health(id);
        if (Availability(id) is { State: AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted, RetryAfter: { } retryAt }
            && retryAt > DateTimeOffset.UtcNow) return health;
        if (health.Healthy || health.RequiresSignIn) return health;
        var gate = _recovery.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            health = Health(id);
            if (health.Healthy || health.RequiresSignIn) return health;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await CheckHealthAsync(id, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            return Health(id);
        }
        finally { gate.Release(); }
    }

    public AgentDetection? LastDetection(string id) => Get(id) is { } adapter && _detections.TryGetValue(adapter.Id, out var detection) ? detection : null;

    /// <summary>Refresh the executable path before each run; installs and PATH changes need no manual scan.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _detectedAt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan DetectionReuse = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The detection a run or a screen uses. A detection from the last two minutes is reused while its program file still exists:
    /// a full detection scans every PATH folder and reads version files, and screens and requests called it on the UI thread for every agent.
    /// An explicit <see cref="Detect"/> (Re-detect, after an install) always scans again.
    /// </summary>
    public AgentDetection DetectionForRun(string id)
    {
        var key = Get(id)?.Id ?? id;
        if (_detections.TryGetValue(key, out var known) && _detectedAt.TryGetValue(key, out var at) && DateTimeOffset.UtcNow - at < DetectionReuse
            && known.Path is { Length: > 0 } path && (File.Exists(path) || Directory.Exists(path)))
            return known;
        return Detect(id);
    }

    public AgentHealth Health(string id)
    {
        var key = Get(id)?.Id ?? id;
        if (_availability.TryGetValue(key, out var signal)
            && signal.State is AgentAvailabilityState.RateLimited or AgentAvailabilityState.UsageExhausted
            && signal.RetryAfter is { } retryAt && retryAt > DateTimeOffset.UtcNow)
            return new(false, signal.State + (signal.Code.Length > 0 ? ": " + signal.Code : "") + $". T-Rex tries again at {retryAt.ToLocalTime():HH:mm}.", retryAt);
        var detection = LastDetection(key);
        if (detection is { Status: AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported })
            return new AgentHealth(false, detection.Reason, null);
        // The agent's own check said it is signed out or not working: no work goes to it until a later check or detection says otherwise.
        if (detection is { Status: AgentStatus.AuthRequired or AgentStatus.Broken } && Get(key) is { } checkedAdapter)
            return new AgentHealth(false, UnhealthyReason(checkedAdapter, detection), null, detection.Status == AgentStatus.AuthRequired);
        if (_health.TryGetValue(key, out var entry) && !entry.Health.Healthy)
        {
            if (entry.Health.RetryAfter is { } retry && retry <= DateTimeOffset.UtcNow)
            {
                _health.TryRemove(key, out _);
                return new AgentHealth(true, "", null);
            }
            return entry.Health;
        }
        return new AgentHealth(true, "", null);
    }

    /// <summary>True when the agent's last run failed and it has not succeeded since (used to prefer another agent first).</summary>
    public bool RecentlyFailed(string id) => _health.TryGetValue(Get(id)?.Id ?? id, out var entry) && entry.Streak > 0;

    public void RegisterResult(string id, bool success, string reason = "", bool immediate = false, bool authRequired = false)
    {
        var key = Get(id)?.Id ?? id;
        if (success) { _health[key] = (0, new AgentHealth(true, "", null)); return; }
        _health.AddOrUpdate(key,
            _ => immediate ? (1, Unhealthy(reason, authRequired)) : (1, new AgentHealth(true, reason, null)),
            (_, current) =>
            {
                var streak = current.Streak + 1;
                return immediate || streak >= 2 ? (streak, Unhealthy(reason, authRequired)) : (streak, current.Health with { Reason = reason });
            });
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> _replySeconds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records how long a quick reply took end to end, as a moving average (most of it is the provider CLI starting).</summary>
    public void RecordReplySeconds(string id, double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds)) return;
        _replySeconds.AddOrUpdate(Get(id)?.Id ?? id, seconds, (_, previous) => previous * 0.6 + seconds * 0.4);
    }

    /// <summary>
    /// Expected seconds for a short reply from this agent. Measured replies win; before the first one, a typical cold start
    /// measured on Windows (Claude Code about 4 s, OpenCode about 6 s, Codex about 10 s, Antigravity about 11 s and much more on a cold start).
    /// </summary>
    public double ExpectedReplySeconds(string id)
    {
        var key = Get(id)?.Id ?? id;
        if (_replySeconds.TryGetValue(key, out var measured)) return measured;
        return key switch { "claude-code" => 4, "ollama" => 5, "opencode" => 6, "gemini-cli" => 9, "codex" => 10, "antigravity" => 12, _ => 8 };
    }

    /// <summary>Clears cooldowns, for example after the user signs in and presses "Check again".</summary>
    public void ResetHealth(string? id = null)
    {
        if (id is null) { _health.Clear(); _availability.Clear(); }
        else if (Get(id) is { } adapter) { _health.TryRemove(adapter.Id, out _); _availability.TryRemove(adapter.Id, out _); }
        // A signed-out or broken detection is detected again on next use instead of blocking the agent after the user fixed it.
        foreach (var known in _detections.Where(item => (id is null || Get(id)?.Id == item.Key) && item.Value.Status is AgentStatus.AuthRequired or AgentStatus.Broken).ToList())
            _detections.TryRemove(known.Key, out _);
    }

    private static string UnhealthyReason(IAgentAdapter adapter, AgentDetection detection) => detection.Reason.Length > 0 ? detection.Reason
        : detection.Status == AgentStatus.AuthRequired ? $"{adapter.Name} needs you to sign in." : $"{adapter.Name} is not working.";

    private static AgentHealth Unhealthy(string reason, bool authRequired) => new(false, reason, authRequired ? null : DateTimeOffset.UtcNow + Cooldown, authRequired);
}
