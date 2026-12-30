using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Agents;

/// <summary>
/// Anthropic Claude Code in print mode (<c>claude -p --output-format stream-json</c>).
/// The prompt goes through stdin. Built from the CLI's documented flags.
/// </summary>
public sealed class ClaudeCodeAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    public override AdapterStability Stability => AdapterStability.Stable;
    public override string Id => "claude-code";
    public override string Name => "Claude Code";
    public override string Provider => "Anthropic";
    public override string Description => "Coding, review, planning and documentation.";
    public override ImageTransportKind ImageTransport => ImageTransportKind.WorkspaceReadTool;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.WebResearch, Capability.CodeReview,
        Capability.Testing, Capability.Planning, Capability.Debugging, Capability.Mcp, Capability.Documents, Capability.Skills, Capability.Images,
    };
    public override string DataDestination(string? model) => "Anthropic cloud (Claude)";
    protected override string[] CommandNames => ["claude"];
    protected override string? NpmPackage => "@anthropic-ai/claude-code";
    private static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max", "ultracode"];
    public override ModelSettingsSupport ModelSettings { get; } = new()
    {
        ReasoningEfforts = Efforts, SupportsTools = true, SupportsVision = true,
        Source = "Claude Code image files exposed in the authorized workspace for native Read tool inspection; per-model vision remains catalog-dependent.",
    };

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Npm,
        NpmPackage = "@anthropic-ai/claude-code",
        UpdateArguments = ["update"],
        OfficialUrl = "https://code.claude.com/docs/en/setup",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "irm https://claude.ai/install.ps1 | iex      (in PowerShell; or: winget install Anthropic.ClaudeCode)",
            [OsKind.MacOS] = "curl -fsSL https://claude.ai/install.sh | bash      (or: brew install --cask claude-code)",
            [OsKind.Linux] = "curl -fsSL https://claude.ai/install.sh | bash",
        },
        WhatGetsInstalled = "Claude Code through Anthropic's npm package @anthropic-ai/claude-code (it downloads the native Claude Code program). Anthropic recommends Node.js 22 or later for this method.",
        SizeHint = "about 200 MB",
        AdminNote = "No administrator rights on Windows. On macOS/Linux, do not use sudo; if npm reports a permission error, use Anthropic's native installer instead.",
        AccountNote = "Needs a Claude Pro, Max, Team, Enterprise or Console account (the free plan does not include Claude Code). Your requests and the files it reads go to Anthropic.",
        LoginArguments = [],
        LoginInstructions = "A terminal opens and starts 'claude'. Follow its browser sign-in (or type /login). Claude Code stores the sign-in itself. Close the terminal afterwards.",
        LoginDocsUrl = "https://code.claude.com/docs/en/authentication",
    };

    /// <summary>
    /// Uses the newest installed Claude Code. The Claude desktop app keeps its own, usually much newer, Claude Code
    /// under %APPDATA%\Claude\claude-code\&lt;version&gt;\&lt;build&gt;; an old npm install on PATH (for example 2.0.14)
    /// lists only one model and has no effort option. An explicit TREX_CLAUDE_CODE_PATH always wins.
    /// </summary>
    public override AgentDetection Detect(IPlatformService platform)
    {
        var detection = base.Detect(platform);
        if (Environment.GetEnvironmentVariable("TREX_CLAUDE_CODE_PATH") is { Length: > 0 } || !SupportedPlatforms.Contains(platform.Os)) return detection;
        foreach (var (path, version) in DesktopInstalls(platform.Os))
            if (detection.Path is null || CompareVersions(version, detection.Version) > 0)
                detection = new AgentDetection { Id = Id, Name = Name, Status = AgentStatus.Available, Path = path, Version = version };
        return detection;
    }

    internal static IEnumerable<(string Path, string Version)> DesktopInstalls(OsKind os)
    {
        var root = os switch
        {
            OsKind.Windows => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code"),
            OsKind.MacOS => Path.Combine(UserHome, "Library", "Application Support", "Claude", "claude-code"),
            _ => "",
        };
        if (root.Length == 0 || !Directory.Exists(root)) yield break;
        var name = os == OsKind.Windows ? "claude.exe" : "claude";
        string[] versions;
        try { versions = Directory.GetDirectories(root); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var folder in versions)
        {
            var version = Path.GetFileName(folder);
            if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+")) continue;
            string[] builds;
            try { builds = Directory.GetDirectories(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var build in builds)
                if (File.Exists(Path.Combine(build, name))) yield return (Path.Combine(build, name), version);
        }
    }

    /// <summary>Compares the leading numeric "major.minor.patch" of two version texts; unknown sorts lowest.</summary>
    internal static int CompareVersions(string? left, string? right)
    {
        static Version? Parse(string? value) => System.Text.RegularExpressions.Regex.Match(value ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?") is { Success: true } match
            ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0) : null;
        var (a, b) = (Parse(left), Parse(right));
        return a is null ? b is null ? 0 : -1 : b is null ? 1 : a.CompareTo(b);
    }

    /// <summary>Claude Code reads CLAUDE_CODE_SUBAGENT_MODEL for the subagents it creates.</summary>
    public override bool SupportsSubagentModel => true;
    public override bool TakesToolServers => true;

    // CanDisable is false: Claude Code has no documented setting that turns its sub-agents off, and T-Rex never denies an agent's tool
    // (--disallowedTools) to get the same effect, so the Sub-agents switch is not offered for Claude Code.
    public override SubagentSupport Subagents { get; } = new(Native: true, CanDisable: false, CanLimit: false, CanChooseModel: true,
        "Claude Code starts sub-agents itself through its Agent tool and decides how many. T-Rex can choose their model; it cannot turn them off or set a count.");

    public override async Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AuthCheck.Unknown;
        // Builds before 2.1 have no "auth" command: they would treat "auth status" as a prompt and run (and bill) a real request.
        var result = SupportsAuthCommand(detection.Version)
            ? await RunQuietAsync(detection, ["auth", "status"], "sign-in check", cancellationToken, 8).ConfigureAwait(false)
            : new ProcessResult();
        if (TryParseJson(result.Stdout.Trim()) is { } data && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("loggedIn", out var state) && state.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var environment = AgentEnvironment();
            var where = $"Claude Code reads its sign-in from {CredentialSource(environment, Platform.Os, UserHome)}.";
            var warning = ApiKeyWarning(environment);
            return state.GetBoolean() ? new(AuthState.SignedIn, (warning + " " + where).Trim()) : new(AuthState.SignedOut, ("Claude Code is not signed in. " + where + " " + warning).Trim());
        }
        return WithConfirmation(AuthFromMarkers(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(UserHome, ".claude"),
            UserHome, Platform.Os, name => HasEnvironment(name)), RecentlyVerified(detection.Version));
    }

    /// <summary>Secure-store key of the optional long-lived token made with "claude setup-token". Never written anywhere else.</summary>
    public const string OAuthTokenKey = "agents/claude-code/oauth-token";

    /// <summary>
    /// The user environment, plus the long-lived token from the secure store when the user saved one and has not set their own.
    /// The token goes only to Claude Code child processes, as CLAUDE_CODE_OAUTH_TOKEN; it is never logged.
    /// </summary>
    public override IDictionary<string, string?> AgentEnvironment()
    {
        var environment = base.AgentEnvironment();
        if (!(environment.TryGetValue("CLAUDE_CODE_OAUTH_TOKEN", out var own) && own is { Length: > 0 })
            && Platform.SecureStore.Get(OAuthTokenKey) is { Length: > 0 } token)
            environment["CLAUDE_CODE_OAUTH_TOKEN"] = token;
        return environment;
    }

    /// <summary>Saves the token from "claude setup-token" in the secure store only. An empty value removes it.</summary>
    public bool SaveOAuthToken(string? token)
    {
        token = token?.Trim();
        return string.IsNullOrEmpty(token) ? Platform.SecureStore.Delete(OAuthTokenKey) : Platform.SecureStore.Set(OAuthTokenKey, token);
    }

    /// <summary>
    /// Where Claude Code reads its sign-in from for this environment, in plain words. Per the Claude Code docs: macOS keeps it in the Keychain,
    /// Linux and Windows in .credentials.json under the config folder; CLAUDE_CONFIG_DIR moves the folder; ANTHROPIC_API_KEY and
    /// CLAUDE_CODE_OAUTH_TOKEN take precedence over the saved sign-in.
    /// </summary>
    public static string CredentialSource(IDictionary<string, string?> environment, OsKind os, string home)
    {
        if (environment.TryGetValue("ANTHROPIC_API_KEY", out var key) && key is { Length: > 0 }) return "the ANTHROPIC_API_KEY environment variable (it takes precedence over your saved sign-in)";
        if (environment.TryGetValue("CLAUDE_CODE_OAUTH_TOKEN", out var token) && token is { Length: > 0 }) return "a long-lived token (CLAUDE_CODE_OAUTH_TOKEN)";
        var folder = environment.TryGetValue("CLAUDE_CONFIG_DIR", out var dir) && dir is { Length: > 0 } ? dir : Path.Combine(home, ".claude");
        return os == OsKind.MacOS ? $"the macOS Keychain (config folder {folder})" : Path.Combine(folder, ".credentials.json");
    }

    /// <summary>A warning when ANTHROPIC_API_KEY is set: Claude Code then bills that key instead of the signed-in account.</summary>
    public static string ApiKeyWarning(IDictionary<string, string?> environment) =>
        environment.TryGetValue("ANTHROPIC_API_KEY", out var key) && key is { Length: > 0 }
            ? "ANTHROPIC_API_KEY is set, so Claude Code uses that key (and its billing) instead of your signed-in account. Remove the variable to use the account."
            : "";

    internal static bool SupportsAuthCommand(string? version)
    {
        var match = System.Text.RegularExpressions.Regex.Match(version ?? "", @"(\d+)\.(\d+)");
        if (!match.Success) return true;
        return int.Parse(match.Groups[1].Value) > 2 || int.Parse(match.Groups[1].Value) == 2 && int.Parse(match.Groups[2].Value) >= 1;
    }

    /// <summary>Plan name reported by the last Claude Code initialization ("Claude Pro"). Account e-mail is never read.</summary>
    private string _plan = "";

    /// <summary>
    /// Claude Code does not expose account quota to non-interactive callers. T-Rex sums the per-message token usage that
    /// Claude Code writes to its own local transcripts, labelled as a local count, and shows the plan Claude Code reports.
    /// </summary>
    public Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return Task.FromResult(AccountUsage.NotReported("Claude Code is not installed."));
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(UserHome, ".claude");
        var windows = LocalUsageReaders.ClaudeTranscriptTokens(Path.Combine(config, "projects"), DateTimeOffset.UtcNow, cancellationToken);
        if (windows.Count == 0)
            return Task.FromResult(AccountUsage.NotReported("Claude Code has no local session transcripts yet, and it does not report account quota to other programs."));
        return Task.FromResult(new AccountUsage
        {
            Origin = UsageOrigin.LocalTranscripts, Plan = _plan, TokenWindows = windows,
            Source = "Local Claude Code transcripts (~/.claude/projects)",
            Message = "Counted on this computer from Claude Code's own transcripts. Plan limits are not reported to other programs, so remaining quota is unknown.",
        });
    }

    public override async Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return ModelDiscovery.Unavailable("Claude Code is not installed.");
        var config = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : Path.Combine(UserHome, ".claude");
        // Claude Code answers at once from the list it saved last time and fetches the account's current one beside that. Stopping it on
        // its answer cut that fetch off (live: a list fetched 19 ms before the stop was left as a half-written file), so every refresh
        // showed the old models again. When its saved list is due, it is left running until the new one is saved, and is then asked again.
        var saved = SavedCatalog(config);
        var due = saved is null || CatalogIsDue(saved, DateTimeOffset.UtcNow);
        bool Renewed() => SavedCatalog(config) is { } now && (saved is null || now.FullName != saved.FullName || now.LastWriteTimeUtc != saved.LastWriteTimeUtc);
        var discovery = await CatalogAsync(detection, compatible: false, null, cancellationToken, due ? Renewed : null).ConfigureAwait(false);
        if (due && discovery.Status == ModelDiscoveryStatus.Ok && Renewed()
            && await CatalogAsync(detection, compatible: false, null, cancellationToken).ConfigureAwait(false) is { Status: ModelDiscoveryStatus.Ok } current)
            discovery = current;
        if (discovery is not { Status: ModelDiscoveryStatus.Ok, Notice.Length: 0 }) return discovery;
        return discovery with { Notice = TooOldNotice(config, detection.Version, discovery.Models, DateTimeOffset.UtcNow) };
    }

    /// <summary>How long Claude Code may go on after its answer to save the account's current list.</summary>
    internal static readonly TimeSpan CatalogSaveLimit = TimeSpan.FromSeconds(5);

    /// <summary>The list Claude Code saved last for its command line, or null when it has none.</summary>
    private static FileInfo? SavedCatalog(string configDir)
    {
        try
        {
            var folder = new DirectoryInfo(Path.Combine(configDir, "cache", "model-catalog"));
            return folder.Exists ? folder.GetFiles("*-cc.json").MaxBy(file => file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool CatalogIsDue(FileInfo saved, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(saved.FullName));
            return Num(document.RootElement, "staleAt") is not { } staleAt || staleAt <= now.ToUnixTimeMilliseconds();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return true; }
    }

    /// <summary>
    /// A Claude Code that is too old leaves out models the account already has, without saying so. Claude Code keeps the account's own model
    /// list and its changelog in its cache folder: when that list has a main model this copy did not name, and the changelog knows a newer
    /// Claude Code, the person is told in one line. Only the notice comes from there; the models themselves are always what the program answers.
    /// </summary>
    internal static string TooOldNotice(string configDir, string version, IReadOnlyList<ModelInfo> offered, DateTimeOffset now)
    {
        try
        {
            var cache = Path.Combine(configDir, "cache");
            var changelog = Path.Combine(cache, "changelog.md");
            if (version.Length == 0 || SavedCatalog(configDir) is not { } file || !File.Exists(changelog)) return "";
            var newest = File.ReadLines(changelog).Take(20).Select(line => System.Text.RegularExpressions.Regex.Match(line, @"^## (\d+\.\d+\.\d+)"))
                .FirstOrDefault(match => match.Success)?.Groups[1].Value ?? "";
            if (newest.Length == 0 || CompareVersions(newest, version) <= 0) return "";
            if (now.UtcDateTime - file.LastWriteTimeUtc > TimeSpan.FromDays(7)) return "";
            using var document = JsonDocument.Parse(File.ReadAllText(file.FullName));
            if (Obj(document.RootElement, "catalog") is not { } catalog || Obj(catalog, "config") is not { } config
                || !config.TryGetProperty("models", out var rows) || rows.ValueKind != JsonValueKind.Array) return "";
            var missing = rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object && Str(row, "section") == "main"
                    && Str(row, "id") is { Length: > 0 } id && ModelSelection.Find(offered, id) is null)
                .Select(row => Str(row, "name") ?? Str(row, "id")!).Take(3).ToArray();
            return missing.Length == 0 ? "" : $"Claude Code {string.Join('.', version.Split('.').Take(3))} is too old for {string.Join(", ", missing)}. Update it with: claude update";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    private async Task<ModelDiscovery> CatalogAsync(AgentDetection detection, bool compatible, ProcessResult? rejected, CancellationToken cancellationToken,
        Func<bool>? saved = null)
    {
        const string source = "Claude Code SDK initialization";
        const string request = "{\"type\":\"control_request\",\"request_id\":\"tirex-model-catalog\",\"request\":{\"subtype\":\"initialize\"}}\n";
        ProcessHandle? handle = null;
        IReadOnlyList<ModelInfo>? models = null;
        string? error = null;
        void End() { handle?.CloseStdin(); handle?.Kill(); }
        var result = await Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path, WorkingDirectory = Platform.Paths.DataRoot.EnsureDirectory(),
            Arguments = compatible
                ? ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}"]
                : ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                    "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}", "--no-session-persistence", "--tools", ""],
            StdinText = request, KeepStdinOpen = true, Timeout = TimeSpan.FromSeconds(12), Label = "Claude Code model catalog",
            Environment = AgentEnvironment(), // the same account, config folder and proxy as the sign-in check and the runs
            OnStarted = process => handle = process,
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } message || Str(message, "type") != "control_response"
                    || Obj(message, "response") is not { } envelope || Str(envelope, "request_id") != "tirex-model-catalog") return;
                if (Str(envelope, "subtype") == "success" && Obj(envelope, "response") is { } payload)
                    try
                    {
                        models = ParseModelCatalog(payload);
                        if (Obj(payload, "account") is { } account && Str(account, "subscriptionType") is { Length: > 0 } plan) _plan = plan;
                    }
                    catch (JsonException) { error = "Claude Code sent an unreadable model catalog."; }
                else error = Str(envelope, "error") ?? "Claude Code could not initialize its model catalog.";
                if (saved is null || models is null) End();
                else _ = Task.Run(async () =>
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (clock.Elapsed < CatalogSaveLimit && !saved() && !cancellationToken.IsCancellationRequested) await Task.Delay(100).ConfigureAwait(false);
                    End();
                }, CancellationToken.None);
            },
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (models is not null) return ModelDiscovery.From(models, source, "Claude Code reported no models.");
        // Builds before 2.1 reject --no-session-persistence and --tools but answer the same initialize request without them
        // (live 2.0.14: models [{value "default", displayName "Sonnet", description "Sonnet 4.5 for daily use"}]).
        if (!compatible && error is null && (result.Stderr + " " + result.Stdout).Contains("unknown option", StringComparison.OrdinalIgnoreCase))
            return await CatalogAsync(detection, compatible: true, result, cancellationToken, saved).ConfigureAwait(false);
        if (models is null && error is null && await AliasFallbackAsync(detection, rejected ?? result, cancellationToken).ConfigureAwait(false) is { } aliases)
            return aliases;
        if (error is not null && LooksLikeAuthProblem(error))
            return ModelDiscovery.AuthenticationRequired("Sign in to Claude Code to see its models.", source);
        return ModelDiscovery.CliFailure(result, Name, source);
    }

    /// <summary>
    /// Older Claude Code builds reject the flags the model-catalog request needs (for example
    /// "unknown option '--no-session-persistence'"). Those builds still document the model aliases
    /// they accept in their own --help text, so list exactly those aliases, labelled as such.
    /// </summary>
    private async Task<ModelDiscovery?> AliasFallbackAsync(AgentDetection detection, ProcessResult catalogResult, CancellationToken cancellationToken)
    {
        var failure = (catalogResult.Stderr + " " + catalogResult.Stdout);
        if (!failure.Contains("unknown option", StringComparison.OrdinalIgnoreCase)) return null;
        var help = await RunQuietAsync(detection, ["--help"], "model help", cancellationToken, 10).ConfigureAwait(false);
        var text = help.Stdout + " " + help.Stderr;
        var line = System.Text.RegularExpressions.Regex.Match(text, @"alias for the latest\s+model\s*\(e\.g\.\s*([^)]*)\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        if (!line.Success) return null;
        var aliases = System.Text.RegularExpressions.Regex.Matches(line.Groups[1].Value, @"'([a-z][a-z0-9\-]*)'").Select(match => match.Groups[1].Value)
            .Where(ModelName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (aliases.Length == 0) return null;
        var models = aliases.Select(alias => new ModelInfo { Id = alias, Provider = "Anthropic", DisplayName = char.ToUpperInvariant(alias[0]) + alias[1..] + " (latest)",
            Description = "Alias accepted by this Claude Code version. Update Claude Code to list exact models.", Efforts = [] }).ToArray();
        return ModelDiscovery.From(models, "Claude Code --help aliases (this version cannot list models)", "Claude Code reported no models.")
            with { Notice = $"Claude Code {detection.Version} is too old to say which models it has. Update it with: claude update".Replace("  ", " ") };
    }

    internal static IReadOnlyList<ModelInfo> ParseModelCatalog(JsonElement payload)
    {
        if (!payload.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing Claude Code model catalog.");
        return models.EnumerateArray().Where(model => model.ValueKind == JsonValueKind.Object && ModelName.IsValid(Str(model, "value")))
            .Select(model =>
            {
                var id = Str(model, "value")!;
                var efforts = model.TryGetProperty("supportedEffortLevels", out var levels) && levels.ValueKind == JsonValueKind.Array
                    ? levels.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!).Where(Efforts.Contains).Distinct().ToArray()
                    : [];
                var resolved = Str(model, "resolvedModel");
                var description = Str(model, "description") ?? "";
                if (resolved is { Length: > 0 } && resolved != id) description = (description + " · resolves to " + resolved).Trim(' ', '·');
                return new ModelInfo { Id = id, Provider = "Anthropic", DisplayName = ModelLabels.Complete(id, Str(model, "displayName") ?? "", Str(model, "description") ?? ""),
                    Description = description, Efforts = efforts, ResolvedId = resolved is { Length: > 0 } && resolved != id ? resolved : null,
                    ProviderDisplayName = resolved is { Length: > 0 } && resolved != id ? ModelLabels.FromId(resolved) : null };
            }).DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Fallback for older Claude Code builds. T-Rex looks only for the presence
    /// of its sign-in markers (never their contents): an API key or OAuth token in
    /// the environment, the credentials file (Windows/Linux), or the account entry
    /// that accompanies a Keychain sign-in (macOS).
    /// </summary>
    internal static AuthCheck AuthFromMarkers(string configDir, string home, OsKind os, Func<string, bool> hasEnvironment)
    {
        if (hasEnvironment("ANTHROPIC_API_KEY") || hasEnvironment("ANTHROPIC_AUTH_TOKEN") || hasEnvironment("CLAUDE_CODE_OAUTH_TOKEN"))
            return new AuthCheck(AuthState.SignedIn, "", "API key or token from the environment");
        if (File.Exists(Path.Combine(configDir, ".credentials.json"))) return new AuthCheck(AuthState.SignedIn, "", "Claude account");
        if (os == OsKind.MacOS)
        {
            try
            {
                var state = Path.Combine(home, ".claude.json");
                if (File.Exists(state))
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(state));
                    if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("oauthAccount", out _))
                        return new AuthCheck(AuthState.SignedIn, "Signed in through the macOS Keychain.", "Claude account");
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return AuthCheck.Unknown; }
        }
        return new AuthCheck(AuthState.SignedOut, "Claude Code is not signed in.");
    }

    internal static List<string> BuildArguments(AgentInvocation invocation)
    {
        var args = new List<string> { "-p", "--output-format", "stream-json", "--verbose" };
        // T-Rex never adds --disallowedTools. The user's access level (Settings, or Full under T-Rex's Full Access) adds Claude Code's own
        // documented permission flags (NativeAccess); only a switch the user turned off (project writes, Run commands) moves a call to a
        // permission mode that does not pre-approve what was switched off. Print mode cannot ask, so Claude Code then refuses it.
        var access = invocation.NativeAccess;
        // Least privilege below Full Access: a call that may not write gets a mode that does not pre-approve edits, the same as a user switch
        // that turned project writes off. Full Access narrows nothing, because the user granted everything explicitly.
        var readOnly = !invocation.AllowWrites && access != NativeAccessLevel.Full;
        if (access == NativeAccessLevel.Full && !invocation.WritesSwitchedOff && !invocation.CommandsSwitchedOff)
            args.AddRange(["--permission-mode", "bypassPermissions"]);
        else
        {
            args.AddRange(["--permission-mode", invocation.WritesSwitchedOff || readOnly ? "default" : "acceptEdits"]);
            // These rules pre-approve commands; they add permission and never take any away. Extended pre-approves every command, Standard
            // the shared list (CommandPolicy) and the commands the user approved. With project writes switched off only the shared list and
            // the approved commands are pre-approved; with Run commands switched off none is.
            var rules = new List<string>();
            if (!invocation.CommandsSwitchedOff)
                rules.AddRange(Orchestration.CommandPolicy.ClaudeRules(Orchestration.CommandPolicy.RulesFor(
                    !invocation.WritesSwitchedOff && (invocation.AllowAnyCommand || access != NativeAccessLevel.Standard), invocation.ApprovedCommands)));
            // A server whose every tool T-Rex already checks itself (McpServerSpec.ToolsPreApproved) is pre-approved as a whole; print mode
            // can't ask, so otherwise Claude Code would refuse each of its calls.
            rules.AddRange(invocation.McpServers.Where(server => server.ToolsPreApproved && ModelName.IsSafeKey(server.Name)).Select(server => "mcp__" + server.Name));
            if (rules.Count > 0)
            {
                args.Add("--allowedTools");
                args.AddRange(rules);
            }
        }
        // Stream input keeps the call open to messages the person sends while it works.
        if (invocation.Live is not null) args.AddRange(["--input-format", "stream-json"]);
        if (ModelName.IsValid(invocation.Model)) args.AddRange(["--model", invocation.Model!]);
        if (invocation.Effort is { } effort && Efforts.Contains(effort)) args.AddRange(["--effort", effort]);
        foreach (var folder in invocation.Skills.Select(skill => skill.Folder).Distinct()) args.AddRange(["--add-dir", folder]);
        foreach (var folder in AttachmentFolders(invocation)) args.AddRange(["--add-dir", folder]);
        if (invocation.McpServers.Count > 0)
        {
            // "${NAME}" is expanded by Claude Code from its own environment, so secret values stay off the command line. Each server's variables
            // carry its own scoped names (McpServerEnvironment), so two servers that use the same name never read each other's secret.
            var servers = invocation.McpServers.Where(server => ModelName.IsSafeKey(server.Name)).ToDictionary(
                server => server.Name,
                server => server.IsRemote
                    ? (object)new
                    {
                        type = "http",
                        url = server.Url,
                        headers = RemoteHeaders(server),
                    }
                    : new
                    {
                        command = server.Command,
                        args = server.Arguments,
                        env = server.SecretEnvironment.Keys.ToDictionary(name => name, name => "${" + McpServerEnvironment.Scoped(server, name) + "}"),
                    });
            args.AddRange(["--mcp-config", JsonSerializer.Serialize(new { mcpServers = servers })]);
        }

        // The bearer token goes in Authorization; each named header (for example X-API-Key) carries its own secret under its own name.
        static Dictionary<string, string> RemoteHeaders(McpServerSpec server)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (server.BearerEnvironmentVariable is { Length: > 0 } bearer) headers["Authorization"] = "Bearer ${" + McpServerEnvironment.Scoped(server, bearer) + "}";
            foreach (var (name, secret) in server.SecretHeaders ?? new Dictionary<string, string>())
                if (server.SecretEnvironment.ContainsKey(secret)) headers[name] = "${" + McpServerEnvironment.Scoped(server, secret) + "}";
            return headers;
        }

        // MCP tools switched off reaches Claude Code: only the servers T-Rex supplies (none, unless T-Rex supplied its own) are started, not the
        // ones set up in Claude Code's own user or project configuration. With the switch on, those stay available as before.
        if (invocation.OnlySuppliedTools) args.AddRange(["--tools", ""]);
        if (invocation.McpSwitchedOff)
        {
            args.Add("--strict-mcp-config");
            if (!args.Contains("--mcp-config")) args.AddRange(["--mcp-config", "{\"mcpServers\":{}}"]);
        }
        return args;
    }

    /// <summary>
    /// The arguments (given the file that holds the system prompt) and environment of a Claude Code that stays running and takes one request
    /// per line, with the same permissions and tools <paramref name="invocation"/> gets on its own run. The person's hooks and commands belong
    /// to their own sessions and stay out of it; their account and provider settings stay in.
    /// </summary>
    internal (Func<string, IReadOnlyList<string>> Arguments, IDictionary<string, string?> Environment) WarmSetup(AgentInvocation invocation)
    {
        var args = BuildArguments(invocation with { Live = null });
        args.AddRange(["--input-format", "stream-json", "--include-partial-messages", "--no-session-persistence", "--disable-slash-commands",
            "--settings", "{\"disableAllHooks\":true}"]);
        var environment = AgentEnvironment();
        McpServerEnvironment.Apply(environment, McpServerEnvironment.For(invocation.McpServers, localByOwnName: false));
        environment["ENABLE_TOOL_SEARCH"] = "false";
        return (rules => [.. args, "--system-prompt-file", rules], environment);
    }

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        var result = await RunAtLevelAsync(detection, invocation, cancellationToken).ConfigureAwait(false);
        // The CLI refused the user's access level (for example a policy set by the organization): show its reason and run one level lower,
        // never higher. Only a refusal before any work is retried: a run that used a tool (its side effects are possible, or it is no longer
        // eligible for a fallback) is never launched a second time.
        var level = invocation.NativeAccess;
        if (result.Outcome == RunOutcome.Ok || result.SideEffectsPossible || !result.FallbackEligible
            || !NativeAccess.IsRefusal(Id, level, result.Reason + "\n" + result.Diagnostics)) return result;
        var retry = await RunAtLevelAsync(detection, invocation with { NativeAccess = NativeAccess.Lower(level) }, cancellationToken).ConfigureAwait(false);
        return retry with { AccessNotice = NativeAccess.RefusalNotice(Id, level, result.Reason.Length > 0 ? result.Reason : result.Diagnostics) };
    }

    private async Task<AgentRunResult> RunAtLevelAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (ModelSelection.InvocationProblem(this, invocation.Model, invocation.Effort) is { Length: > 0 } problem)
            return ModelSelection.ConfigurationError(problem);
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Claude Code is not installed.", FallbackEligible = true };
        string? result = null;
        string? error = null;
        var isError = false;
        var toolUses = 0;
        // Tool uses other than file reads may have changed something, the same rule the engine applies to the activity it observes.
        var changingToolUses = 0;
        var observing = invocation with
        {
            OnActivity = activity =>
            {
                if (activity.Kind == ActivityKind.ToolStarted && activity.EventKind != RuntimeEventKind.FileRead) Interlocked.Increment(ref changingToolUses);
                invocation.OnActivity?.Invoke(activity);
            },
        };
        var agentTasks = new Dictionary<string, string>(StringComparer.Ordinal);
        var deniedCommands = new List<string>();
        UsageReport? usage = null;
        // Exempt from the allowlist on purpose: Claude Code signs in and reaches its provider (ANTHROPIC_*, CLAUDE_CODE_*, AWS/Google/Azure cloud credentials, proxy settings) through the user environment. The agent is the program the user chose to run with those credentials.
        var environment = AgentEnvironment();
        if (ModelName.IsValid(invocation.SubagentModel)) environment["CLAUDE_CODE_SUBAGENT_MODEL"] = invocation.SubagentModel!;
        AllowLongCommands(environment);
        McpServerEnvironment.Apply(environment, McpServerEnvironment.For(invocation.McpServers, localByOwnName: false));
        // The supplied tools go to the model with the first message; a tool search first would cost a whole extra round.
        if (invocation.OnlySuppliedTools) environment["ENABLE_TOOL_SEARCH"] = "false";

        IDisposable? live = null;
        ProcessHandle? running = null;
        var prompt = WithSkills(invocation.Prompt, invocation.Skills);
        var run = await Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path,
            Arguments = BuildArguments(invocation),
            WorkingDirectory = invocation.WorkingDirectory,
            KeepOpenedWindows = invocation.AllowWrites,
            StdinText = invocation.Live is null ? prompt : StreamMessage(prompt) + "\n",
            KeepStdinOpen = invocation.Live is not null,
            Timeout = invocation.Timeout,
            Environment = environment,
            Label = $"Claude Code {invocation.Label}",
            OnStarted = handle =>
            {
                invocation.OnProcessStarted?.Invoke(handle.Pid);
                if (invocation.Live is null) return;
                running = handle;
                live = invocation.Live.Attach(message => handle.WriteStdinLine(StreamMessage(LiveInput.Told(message))));
            },
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } evt) return;
                // A result means the turn is over: take no more messages, and closing input lets Claude Code finish what it has and exit.
                if (running is not null && Str(evt, "type") == "result") { live?.Dispose(); running.CloseStdin(); }
                toolUses += HandleOperationalEvent(evt, observing, agentTasks);
                switch (Str(evt, "type"))
                {
                    case "assistant" when Obj(evt, "message") is { } assistant
                        && assistant.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array:
                        foreach (var block in blocks.EnumerateArray())
                            if (Str(block, "type") == "text" && Str(block, "text") is { Length: > 0 } text)
                                invocation.OnResponseText?.Invoke(text + "\n\n");
                        break;
                    case "result":
                        result = Str(evt, "result");
                        isError = evt.TryGetProperty("is_error", out var flag) && flag.ValueKind == JsonValueKind.True;
                        if (isError) error = result ?? Str(evt, "subtype");
                        if (invocation.AllowCommands) deniedCommands.AddRange(DeniedCommands(evt));
                        decimal? cost = evt.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : null;
                        var u = Obj(evt, "usage");
                        usage = new UsageReport
                        {
                            InputTokens = u is { } x ? Num(x, "input_tokens") : null, OutputTokens = u is { } y ? Num(y, "output_tokens") : null,
                            CachedInputTokens = u is { } z ? Num(z, "cache_read_input_tokens") : null, CostUsd = cost, Source = "Claude Code",
                            RawMetadata = u is { } reported ? ProviderUsage.NumericMetadata(reported) : new Dictionary<string, string>(),
                        };
                        break;
                }
            },
        }, cancellationToken).ConfigureAwait(false);
        live?.Dispose();

        if (!isError && result is { Length: > 0 } && run.Outcome == ProcessOutcome.Ok)
        {
            RecordVerified(detection.Version);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = result.Trim(), Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                StreamsIncomplete = run.StreamsIncomplete, DeniedCommands = deniedCommands };
        }
        var failure = FailureFrom(run, error);
        return failure with { Usage = usage, FallbackEligible = failure.FallbackEligible && toolUses == 0, DeniedCommands = deniedCommands,
            SideEffectsPossible = failure.SideEffectsPossible || Volatile.Read(ref changingToolUses) > 0 };
    }

    private static string StreamMessage(string text) => JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = text } });

    /// <summary>The Bash commands a print-mode run was denied, from the result event's permission_denials.</summary>
    internal static IEnumerable<string> DeniedCommands(JsonElement resultEvent)
    {
        if (!resultEvent.TryGetProperty("permission_denials", out var denials) || denials.ValueKind != JsonValueKind.Array) yield break;
        foreach (var denial in denials.EnumerateArray())
            if (IsShell(Str(denial, "tool_name")) && Obj(denial, "tool_input") is { } input && Str(input, "command") is { Length: > 0 } command)
                yield return command;
    }

    /// <summary>The tools that run a command. On Windows Claude Code has PowerShell beside Bash.</summary>
    private static bool IsShell(string? tool) => tool is "Bash" or "PowerShell";

    /// <summary>
    /// Claude Code ends a command after ten minutes, and again ten minutes after moving it to the background, whether it moves or not: a large
    /// download never finishes. T-Rex watches whether the command works and stops one that hangs, so its own time is only a far limit here.
    /// </summary>
    private static readonly string[] CommandLimits = ["BASH_MAX_TIMEOUT_MS", "BASH_DEFAULT_BACKGROUND_TIMEOUT_MS", "CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS"];
    internal static void AllowLongCommands(IDictionary<string, string?> environment)
    {
        foreach (var name in CommandLimits)
            if (!environment.TryGetValue(name, out var chosen) || string.IsNullOrWhiteSpace(chosen)) environment[name] = "14400000";
    }

    internal static int HandleOperationalEvent(JsonElement evt, AgentInvocation invocation, Dictionary<string, string> agentTasks)
    {
        var type = Str(evt, "type");
        if (type == "system")
        {
            var subtype = Str(evt, "subtype") ?? "";
            var taskId = Str(evt, "task_id") ?? "";
            if (taskId.Length == 0) return 0;
            if (subtype == "task_started")
            {
                if (Str(evt, "task_type") is not ("local_agent" or "remote_agent")) return 0;
                if (agentTasks.Count < 1000) agentTasks[taskId] = Str(evt, "tool_use_id") ?? "";
            }
            else if (!agentTasks.ContainsKey(taskId) || subtype is not ("task_progress" or "task_notification")) return 0;
            var status = Str(evt, "status") ?? "";
            var kind = subtype == "task_started" ? RuntimeEventKind.SubAgentStarted
                : subtype == "task_notification" && status == "completed" ? RuntimeEventKind.SubAgentCompleted
                : subtype == "task_notification" && status == "failed" ? RuntimeEventKind.Error : RuntimeEventKind.Status;
            var reported = Obj(evt, "usage");
            var usage = reported is { } u ? new UsageReport
            {
                InputTokens = Num(u, "input_tokens"), OutputTokens = Num(u, "output_tokens"),
                CachedInputTokens = Num(u, "cache_read_input_tokens"), Source = "Claude Code sub-agent", RawMetadata = ProviderUsage.NumericMetadata(u),
            } : null;
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, kind switch
            {
                RuntimeEventKind.SubAgentStarted => "Sub-agent started",
                RuntimeEventKind.SubAgentCompleted => "Sub-agent completed",
                RuntimeEventKind.Error => "Sub-agent failed",
                _ => "Sub-agent working",
            })
            {
                EventKind = kind, NativeType = "system/" + subtype, Id = taskId, ChildAgent = taskId,
                ParentId = agentTasks.GetValueOrDefault(taskId) ?? "", Usage = usage,
                // Notification summaries can contain child transcripts. Only task descriptions and tool names are operational.
                Detail = Redactor.Redact(Shorten(Str(evt, "description") ?? "", 1000))
                    + (Str(evt, "last_tool_name") is { } tool ? "\nTool: " + Shorten(tool, 200) : "")
                    + (status.Length > 0 ? "\nProvider state: " + status : ""),
            });
            return 0;
        }
        if (type is not ("assistant" or "user") || Obj(evt, "message") is not { } message
            || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return 0;
        var parent = Str(evt, "parent_tool_use_id") ?? "";
        var child = parent.Length == 0 ? "" : agentTasks.FirstOrDefault(pair => !pair.Key.StartsWith("tool:", StringComparison.Ordinal)
            && !pair.Key.StartsWith("path:", StringComparison.Ordinal) && pair.Value == parent).Key ?? "";
        var toolUses = 0;
        foreach (var part in content.EnumerateArray())
        {
            if (Str(part, "type") == "tool_use" && type == "assistant")
            {
                toolUses++;
                var input = Obj(part, "input");
                var target = input is { } i ? Str(i, "file_path") ?? Str(i, "command") ?? Str(i, "pattern") ?? Str(i, "url") ?? "" : "";
                var toolName = Str(part, "name") ?? "";
                var id = Str(part, "id") ?? "";
                if (id.Length > 0 && agentTasks.Count < 1000)
                {
                    agentTasks["tool:" + id] = toolName;
                    if (input is { } fileInput && Str(fileInput, "file_path") is { } filePath)
                        agentTasks["path:" + id] = Redactor.Redact(filePath);
                }
                var url = Uri.TryCreate(input is { } urlInput ? Str(urlInput, "url") : null, UriKind.Absolute, out var parsed) ? parsed : null;
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, $"{toolName}{(target.Length > 0 ? ": " + Shorten(Redactor.Redact(target), 120) : "")}")
                {
                    Surface = toolName.Contains("browser", StringComparison.OrdinalIgnoreCase) || toolName.Contains("navigate", StringComparison.OrdinalIgnoreCase) ? AgentSurface.Browser
                        : IsShell(toolName) ? AgentSurface.Terminal : AgentSurface.Activity,
                    EventKind = toolName == "Read" ? RuntimeEventKind.FileRead
                        : toolName.StartsWith("mcp__", StringComparison.Ordinal) ? RuntimeEventKind.McpCall : null,
                    Id = id, ParentId = parent, ChildAgent = child, NativeType = "assistant/tool_use",
                    Path = input is { } file ? Redactor.Redact(Str(file, "file_path") ?? "") : "",
                    Purpose = IsShell(toolName) && input is { } shell ? Redactor.Redact(Shorten(Str(shell, "description") ?? "", 200)) : "",
                    Detail = Redactor.Redact(Shorten(target, 8000)), Url = url, WorkingDirectory = invocation.WorkingDirectory,
                });
            }
            else if (Str(part, "type") == "tool_result" && type == "user")
            {
                var id = Str(part, "tool_use_id") ?? "";
                if (!agentTasks.TryGetValue("tool:" + id, out var tool)) continue;
                var terminal = IsShell(tool);
                if (terminal && Str(part, "content") is { Length: > 0 } output)
                    invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Output, Redactor.Redact(Shorten(output, 8000)))
                    { Surface = AgentSurface.Terminal, Id = id, ParentId = parent, ChildAgent = child, NativeType = "user/tool_result" });
                var failed = part.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True;
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, tool + (failed ? " failed" : " result reported"))
                {
                    EventKind = failed ? RuntimeEventKind.Error
                        : tool is "Edit" or "MultiEdit" or "Write" or "NotebookEdit" ? RuntimeEventKind.FileChanged : null,
                    Surface = terminal ? AgentSurface.Terminal : AgentSurface.Activity,
                    Id = id, ParentId = parent, ChildAgent = child, NativeType = "user/tool_result", Path = agentTasks.GetValueOrDefault("path:" + id) ?? "",
                    // The protocol does not provide a command exit code here.
                });
            }
        }
        return toolUses;
    }
}
