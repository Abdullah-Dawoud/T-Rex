using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>Shared behaviour for agents that are driven through their command-line interface.</summary>
public abstract partial class CliAgentAdapter : IAgentAdapter
{
    protected CliAgentAdapter(ProcessRunner runner, IPlatformService platform)
    {
        Runner = runner;
        Platform = platform;
    }

    protected ProcessRunner Runner { get; }
    protected IPlatformService Platform { get; }

    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string Provider { get; }
    public abstract string Description { get; }
    public virtual AdapterStability Stability => AdapterStability.Beta;
    public abstract IReadOnlySet<Capability> Capabilities { get; }
    public virtual ImageTransportKind ImageTransport => Capabilities.Contains(Capability.Images) ? ImageTransportKind.WorkspaceReadTool : ImageTransportKind.None;
    public virtual bool CanWriteFiles => Capabilities.Contains(Capability.WriteFiles);
    public virtual bool CanEnforceReadOnly => false;
    public virtual double CharsPerToken => 3.0;
    public virtual int PromptOverheadTokens => 128;
    public virtual bool RetriesOnceAfterEarlyStop => false;
    public virtual bool SupportsSubagentModel => false;
    public virtual bool TakesToolServers => false;
    public virtual SubagentSupport Subagents => SubagentSupport.NotControllable;
    public virtual IReadOnlySet<OsKind> SupportedPlatforms { get; } = new HashSet<OsKind> { OsKind.Windows, OsKind.MacOS, OsKind.Linux };
    public virtual int MaxConcurrentRuns => 2;
    public virtual ModelSettingsSupport ModelSettings => new()
    {
        SupportsTools = Capabilities.Contains(Capability.ReadFiles) || Capabilities.Contains(Capability.RunCommands),
        SupportsVision = Capabilities.Contains(Capability.Images),
        Source = $"{Name}'s command-line options (--model).",
    };
    public virtual PrivacyKind PrivacyFor(string? model) => PrivacyKind.Cloud;
    public abstract string DataDestination(string? model);

    protected abstract string[] CommandNames { get; }
    protected virtual string? NpmPackage => null;
    protected virtual string[] VersionArguments => ["--version"];

    public virtual AgentDetection Detect(IPlatformService platform)
    {
        if (!SupportedPlatforms.Contains(platform.Os))
            return new AgentDetection { Id = Id, Name = Name, Status = AgentStatus.PlatformUnsupported, Reason = $"{Name} is not available for {platform.Os}." };
        var path = ToolLocator.Locate(platform, Id, CommandNames);
        if (path is null)
            return new AgentDetection { Id = Id, Name = Name, Status = AgentStatus.NotInstalled, Reason = $"{Name} is not installed." };
        return new AgentDetection { Id = Id, Name = Name, Status = AgentStatus.Available, Path = path, Version = ToolLocator.ReadVersion(path, NpmPackage) };
    }

    public virtual async Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return detection;
        var result = await Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path, Arguments = VersionArguments, WorkingDirectory = Platform.Paths.DataRoot.EnsureDirectory(),
            Timeout = TimeSpan.FromSeconds(30), Label = $"{Name} health check", Environment = AgentEnvironment(), // the same environment as sign-in and runs
        }, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            var version = detection.Version;
            if (VersionPattern().Match(result.Stdout + " " + result.Stderr) is { Success: true } match) version = match.Value;
            return detection with { Status = AgentStatus.Supported, Version = version, Reason = "", CheckedAt = DateTimeOffset.UtcNow };
        }
        var detail = FirstMeaningfulLine(result.Stderr) ?? FirstMeaningfulLine(result.Stdout) ?? result.ErrorMessage;
        return detection with
        {
            Status = LooksLikeAuthProblem(result.Stdout + result.Stderr) ? AgentStatus.AuthRequired : AgentStatus.Broken,
            Reason = $"{Name} did not respond to a version check: {Redactor.Redact(detail)}",
            CheckedAt = DateTimeOffset.UtcNow,
        };
    }

    public abstract AgentSetupInfo Setup { get; }

    /// <summary>False when the sign-in check could itself start a sign-in (then T-Rex runs it only when the user asks).</summary>
    public virtual bool PassiveAuthCheck => true;

    public virtual Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(AuthCheck.Unknown);

    public virtual Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        Task.FromResult(ModelDiscovery.Unavailable($"{Name} has no command that lists its models. Use Auto, or enter a model ID under Advanced."));

    /// <summary>Runs a short, quota-free helper command of this agent (status, model list).</summary>
    protected Task<ProcessResult> RunQuietAsync(AgentDetection detection, IReadOnlyList<string> arguments, string label, CancellationToken cancellationToken, int seconds = 30,
        string? workingDirectory = null) =>
        Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path!, Arguments = arguments, WorkingDirectory = workingDirectory ?? Platform.Paths.DataRoot.EnsureDirectory(),
            Timeout = TimeSpan.FromSeconds(seconds), Label = $"{Name} {label}", Environment = AgentEnvironment(),
        }, cancellationToken);

    /// <summary>
    /// The one environment this agent's sign-in, sign-in check and runs share, so a sign-in is written where the check and the run read it
    /// (config folder variables, managed PATH, proxy settings).
    /// </summary>
    public virtual IDictionary<string, string?> AgentEnvironment() => Platform.ChildEnvironment();

    /// <summary>Folders holding the user's attachments, to be made readable for the agent.</summary>
    protected static IEnumerable<string> AttachmentFolders(AgentInvocation invocation) =>
        invocation.Attachments.Select(attachment => Path.GetDirectoryName(attachment.Path)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    protected static bool IsImageFile(string path) => Trex.Core.Attachments.AttachmentService.Classify(path) == Trex.Core.Attachments.AttachmentKind.Image;

    /// <summary>True when an environment variable is set (the value is never read further).</summary>
    protected static bool HasEnvironment(params string[] names) => names.Any(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));

    protected static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public abstract Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken);

    [GeneratedRegex(@"\d+\.\d+(?:\.\d+)?(?:[-+][0-9A-Za-z.\-]+)?")]
    protected static partial Regex VersionPattern();

    [GeneratedRegex(@"(?i)(not logged in|not signed in|login required|please (log|sign) ?in|must (log|sign) ?in|unauthenticated|authentication required|invalid api key|401 unauthorized|auth(entication)? (failed|error)|set an auth method)")]
    private static partial Regex AuthPattern();

    protected static bool LooksLikeAuthProblem(string text) => AuthPattern().IsMatch(text);

    protected static string? FirstMeaningfulLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var line = lines.FirstOrDefault(item => Regex.IsMatch(item, "(?i)error|fail|denied|not found|unable|invalid")) ?? lines.FirstOrDefault();
        return line is null ? null : (line.Length > 300 ? line[..300] + "..." : line);
    }

    /// <summary>Appends enabled skills to a prompt: name, description and where to read the full instructions.</summary>
    internal static string WithSkills(string prompt, IReadOnlyList<SkillContext> skills)
    {
        if (skills.Count == 0) return prompt;
        var builder = new StringBuilder(prompt);
        var assigned = skills.Where(skill => skill.Assigned).ToList();
        var optional = skills.Where(skill => !skill.Assigned).ToList();
        if (assigned.Count > 0)
        {
            builder.Append("\n\nSKILLS CHOSEN FOR THIS TASK (by you or T-Rex's planner; each SKILL.md holds the instructions. "
                + "One that turns out not to fit can be left out, with a word why. A skill grants no permission):\n");
            AppendSkills(builder, assigned);
        }
        if (optional.Count > 0)
        {
            builder.Append(assigned.Count > 0 ? "\nOTHER SKILLS" : "\n\nSKILLS")
                .Append(" (optional; the SKILL.md of one that fits your work holds its instructions. A skill grants no permission):\n");
            AppendSkills(builder, optional);
        }
        return builder.AppendLine().AppendLine(HostIdentity.Instructions).ToString();
    }

    private static void AppendSkills(StringBuilder builder, IReadOnlyList<SkillContext> skills)
    {
        // Skills in the same folder share its path, so it is written once: thirty full paths cost more than what the skills say.
        var home = skills.Select(skill => Path.GetDirectoryName(skill.Folder) ?? "").GroupBy(folder => folder, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).First() is { } most && most.Key.Length > 0 && most.Count() > 1 ? most.Key : null;
        if (home is not null) builder.Append("Instructions: ").Append(Path.Combine(home, "<name in brackets>", "SKILL.md")).Append('\n');
        foreach (var skill in skills)
        {
            // One line per skill, said once: what it is, and where its instructions are. The line is never blank and never repeated.
            var blurb = Trex.Core.Skills.SkillBlurb.One(skill.Guidance, skill.Description);
            builder.Append("- ").Append(skill.Name).Append(blurb.Length > 0 ? ": " + blurb : "")
                .Append(home is not null && string.Equals(Path.GetDirectoryName(skill.Folder), home, StringComparison.OrdinalIgnoreCase)
                    ? " [" + Path.GetFileName(skill.Folder) + "]\n" : " (instructions: " + Path.Combine(skill.Folder, "SKILL.md") + ")\n");
            if (skill.Assigned && skill.AssignedReason.Length > 0) builder.Append("  Chosen because: ").Append(skill.AssignedReason).Append('\n');
            if (skill.InlineInstructions is { Length: > 0 } inline)
                builder.Append("  Instructions:\n").Append(inline).Append('\n');
        }
    }

    /// <summary>
    /// The account is signed in but the provider rejects this client or tier (Gemini CLI: IneligibleTierError, exit 55).
    /// That is not a sign-in problem, so the user is not sent to sign in again.
    /// </summary>
    public static bool IsUnsupportedClientFailure(string output) =>
        output.Contains("IneligibleTierError", StringComparison.Ordinal)
        || output.Contains("is no longer supported for Gemini Code Assist", StringComparison.OrdinalIgnoreCase);

    // A request that really succeeded is the only proof that the provider accepts this account. It is remembered
    // per installed version for two weeks, so the CLI and the app agree without sending a prompt for a status check.
    private string VerifiedFile => Path.Combine(Platform.Paths.CacheRoot, "provider-status", Id + "-verified.json");

    internal void RecordVerified(string? version)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(VerifiedFile)!);
            File.WriteAllText(VerifiedFile, System.Text.Json.JsonSerializer.Serialize(new { version = version ?? "", at = DateTimeOffset.UtcNow }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal void ClearVerified()
    {
        try { if (File.Exists(VerifiedFile)) File.Delete(VerifiedFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal bool RecentlyVerified(string? installedVersion)
    {
        try
        {
            if (!File.Exists(VerifiedFile)) return false;
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(VerifiedFile));
            var version = document.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var at = document.RootElement.TryGetProperty("at", out var a) && a.TryGetDateTimeOffset(out var parsed) ? parsed : DateTimeOffset.MinValue;
            return version == (installedVersion ?? "") && DateTimeOffset.UtcNow - at < TimeSpan.FromDays(14);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    /// <summary>A sign-in read from files or variables stays unconfirmed until a recent successful run backs it.</summary>
    internal static AuthCheck WithConfirmation(AuthCheck fromMarkers, bool verifiedByRun) =>
        fromMarkers.State == AuthState.SignedIn && !verifiedByRun ? fromMarkers with { Confirmed = false } : fromMarkers;

    /// <summary>Maps a finished process to an agent result for the common failure cases.</summary>
    protected AgentRunResult FailureFrom(ProcessResult run, string? extraDetail = null)
    {
        var detail = extraDetail ?? FirstMeaningfulLine(run.Stderr) ?? FirstMeaningfulLine(run.Stdout) ?? run.ErrorMessage;
        var auth = LooksLikeAuthProblem(run.Stdout + "\n" + run.Stderr + "\n" + extraDetail);
        var unsupportedClient = IsUnsupportedClientFailure(run.Stdout + "\n" + run.Stderr + "\n" + extraDetail);
        var (outcome, reason, eligible) = run.Outcome switch
        {
            ProcessOutcome.Cancelled => (RunOutcome.Cancelled, run.HostTermination == "runner_shutdown" ? "Stopped during T-Rex runtime shutdown." : "Provider execution cancelled.", false),
            ProcessOutcome.TimedOut => (RunOutcome.TimedOut, $"{Name} did not finish in time and was stopped.", false),
            ProcessOutcome.StartFailed => (RunOutcome.StartFailed, $"{Name} could not be started: {run.ErrorMessage}", true),
            ProcessOutcome.Error => (RunOutcome.Failed, $"{Name} run failed: {run.ErrorMessage}", true),
            _ when unsupportedClient => (RunOutcome.Failed, $"{Name} signed in, but Google no longer allows this client on the free personal tier, so signing in again will not help. Use Antigravity, or give {Name} a Gemini API key (GEMINI_API_KEY).", true),
            _ when auth => (RunOutcome.AuthRequired, $"{Name} needs you to sign in. Open {Name} once, sign in, then try again.", true),
            ProcessOutcome.ExitNonZero => (RunOutcome.Failed, $"{Name} stopped with exit code {run.ExitCode}. {detail}".Trim(), true),
            _ => (RunOutcome.NoResult, $"{Name} finished without returning a result. {detail}".Trim(), true),
        };
        var transport = outcome is RunOutcome.Failed or RunOutcome.NoResult
            ? ProviderConnectionStatus.FromTransportError(run.Stderr + "\n" + extraDetail, run.StreamsIncomplete) : null;
        return new AgentRunResult
        {
            Outcome = outcome, Reason = Redactor.Redact(reason), FallbackEligible = eligible,
            CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
            ProcessOutcome = run.Outcome, HostTermination = run.HostTermination, StreamsIncomplete = run.StreamsIncomplete,
            Failure = transport,
        };
    }

    protected static JsonElement? TryParseJson(string line)
    {
        if (line.Length == 0 || line[0] != '{') return null;
        try { using var document = JsonDocument.Parse(line); return document.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    protected static string? Str(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    protected static long? Num(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    protected static JsonElement? Obj(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    protected static string Shorten(string text, int max = 140)
    {
        var single = Regex.Replace(text, @"\s+", " ").Trim();
        return single.Length <= max ? single : single[..(max - 3)] + "...";
    }
}

internal static class PathExtensions
{
    /// <summary>Creates the folder owner-only: every folder T-Rex makes goes through the same rule.</summary>
    public static string EnsureDirectory(this string path) => Platform.OwnerOnly.Directory(path);
}
