using System.Text;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>
/// OpenCode (anomalyco/opencode) through <c>opencode run --format json</c>: the
/// prompt goes through stdin, events arrive as one JSON object per line
/// (step_start, tool_use, text, step_finish, error). Read-only turns use
/// OpenCode's built-in "plan" agent; writing turns auto-approve permissions that
/// OpenCode's own configuration does not deny.
/// </summary>
public sealed class OpenCodeAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    public override string Id => "opencode";
    public override string Name => "OpenCode";
    public override string Provider => "OpenCode (many providers)";

    public override SubagentSupport Subagents { get; } = new(Native: true, CanDisable: false, CanLimit: false, CanChooseModel: false,
        "OpenCode has its own sub-agents (configured in OpenCode's own agent settings). T-Rex does not control or count them.");
    public override string Description => "Open-source coding agent for many model providers, including free and local models.";
    public override ImageTransportKind ImageTransport => ImageTransportKind.FileArgument;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.WebResearch, Capability.CodeReview,
        Capability.Testing, Capability.Planning, Capability.Debugging, Capability.Documents, Capability.Images,
    };
    protected override string[] CommandNames => ["opencode"];
    protected override string? NpmPackage => "opencode-ai";

    /// <summary>Models are "provider/model"; Ollama models without "cloud" run on this computer.</summary>
    public override PrivacyKind PrivacyFor(string? model) => model switch
    {
        null or "" => PrivacyKind.Mixed,
        _ when model.StartsWith("ollama/", StringComparison.OrdinalIgnoreCase) && !OllamaAdapter.IsCloudModel(model) => PrivacyKind.Local,
        _ => PrivacyKind.Cloud,
    };

    public override string DataDestination(string? model) => model switch
    {
        null or "" => "OpenCode's default model provider",
        _ when PrivacyFor(model) == PrivacyKind.Local => "This computer (Ollama through OpenCode)",
        _ when model.StartsWith("opencode/", StringComparison.OrdinalIgnoreCase) => "OpenCode Zen (cloud)",
        _ => $"{model.Split('/')[0]} cloud (through OpenCode)",
    };

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Npm,
        NpmPackage = "opencode-ai",
        OfficialUrl = "https://opencode.ai/docs/",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "npm install -g opencode-ai   (or: scoop install opencode / choco install opencode)",
            [OsKind.MacOS] = "curl -fsSL https://opencode.ai/install | bash   (or: brew install anomalyco/tap/opencode)",
            [OsKind.Linux] = "curl -fsSL https://opencode.ai/install | bash",
        },
        WhatGetsInstalled = "OpenCode (npm package opencode-ai) in your npm global folder.",
        SizeHint = "not published",
        AdminNote = "Usually no administrator rights. On macOS/Linux, npm needs them only if Node.js was installed system-wide.",
        AccountNote = "Works without an account with OpenCode's free models and your local Ollama models. Other providers need their own sign-in or key. Data goes to the provider of the model you pick.",
        LoginArguments = ["auth", "login"],
        LoginInstructions = "A terminal opens and runs 'opencode auth login'. Pick a provider and follow its sign-in; OpenCode stores the credentials itself. Free OpenCode models and local Ollama models need no sign-in.",
        LoginDocsUrl = "https://opencode.ai/docs/providers/",
    };

    public override async Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AuthCheck.Unknown;
        // 'opencode auth list' shows saved provider credentials; free and local models work without any.
        var result = await RunQuietAsync(detection, ["auth", "list"], "sign-in check", cancellationToken, 30).ConfigureAwait(false);
        if (!result.Succeeded) return new AuthCheck(AuthState.Unknown, Redactor.Redact(FirstMeaningfulLine(result.Stderr + "\n" + result.Stdout) ?? result.ErrorMessage));
        return string.IsNullOrWhiteSpace(result.Stdout) || System.Text.RegularExpressions.Regex.IsMatch(result.Stdout,
            @"\b(?:no (?:authenticated|connected|saved|stored)\b|no (?:credentials|providers|accounts)\b|0 (?:credentials|providers|accounts)\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))
            ? new AuthCheck(AuthState.NotRequired, "OpenCode listed no signed-in providers. Connect a provider if its model catalog is empty.")
            : WithConfirmation(new AuthCheck(AuthState.SignedIn, "", "OpenCode listed provider accounts"), RecentlyVerified(detection.Version));
    }

    /// <summary>
    /// Token usage that OpenCode itself records, read with 'opencode stats --json' (no model is called).
    /// OpenCode routes to many providers and has no single account quota, so a ring percentage needs a user-set token budget.
    /// </summary>
    public async Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AccountUsage.NotReported("OpenCode is not installed.");
        const string source = "OpenCode (opencode stats --json)";
        var week = await RunQuietAsync(detection, ["stats", "--days", "7", "--cost", "--json"], "usage stats", cancellationToken, 30).ConfigureAwait(false);
        if (!week.Succeeded || LocalUsageReaders.ParseOpenCodeStats(week.Stdout) is not { } weekly)
            return AccountUsage.NotReported("This OpenCode version did not report usage statistics (opencode stats --json). Update OpenCode to see token usage.");
        var today = await RunQuietAsync(detection, ["stats", "--days", "0", "--json"], "usage stats today", cancellationToken, 30).ConfigureAwait(false);
        var windows = new List<TokenWindow>();
        if (today.Succeeded && LocalUsageReaders.ParseOpenCodeStats(today.Stdout) is { } daily) windows.Add(new("Today", daily.Tokens, TimeSpan.FromDays(1)));
        windows.Add(new("Last 7 days", weekly.Tokens, LocalUsageReaders.SevenDays));
        return new AccountUsage { Origin = UsageOrigin.ProviderTokens, Source = source, TokenWindows = windows, CostUsd = weekly.Cost,
            Message = "OpenCode reports tokens, not an account quota, so no percentage is shown." };
    }

    public override Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        DiscoverModelsAsync(detection, false, cancellationToken);

    internal async Task<ModelDiscovery> DiscoverModelsAsync(AgentDetection detection, bool refresh, CancellationToken cancellationToken,
        string? projectPath = null)
    {
        if (detection.Path is null) return ModelDiscovery.Unavailable("OpenCode is not installed.");
        var major = MajorVersion(detection.Version);
        if (major is null)
        {
            var version = await RunQuietAsync(detection, ["--version"], "version", cancellationToken, 5).ConfigureAwait(false);
            if (!version.Succeeded) return ModelDiscovery.CliFailure(version, Name, "opencode --version");
            major = MajorVersion(version.Stdout + "\n" + version.Stderr);
        }
        var v2 = major >= 2;
        // The native listing is authoritative: it includes plugin and configured-endpoint models that the API catalog can omit
        // (live OpenCode 2.0.10: `api model.list` returned no rows while `models` listed 490). The API only enriches it,
        // or stands in when the listing stays empty after the cold-start recheck.
        var args = DiscoveryArguments(v2, refresh);
        var source = "opencode " + string.Join(' ', args);
        var result = await RunQuietAsync(detection, args, "model list", cancellationToken, 24, projectPath).ConfigureAwait(false);
        var compatibilityDiagnostic = "";
        if (v2 && result.Succeeded && !result.OutputTruncated && string.IsNullOrWhiteSpace(result.Stdout))
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            var retry = await RunQuietAsync(detection, [.. args, "--print-logs"], "model list retry", cancellationToken, 10, projectPath).ConfigureAwait(false);
            compatibilityDiagnostic = CatalogCompatibilityDiagnostic(retry.Stderr);
            if (retry.Succeeded && !retry.OutputTruncated) result = retry;
        }
        if (!result.Succeeded)
        {
            var failure = ModelDiscovery.CliFailure(result, Name, source);
            if (v2 && failure.Status == ModelDiscoveryStatus.Failed && (result.Stderr + "\n" + result.Stdout)
                .Contains("server process exited with code", StringComparison.OrdinalIgnoreCase))
                return ModelDiscovery.Offline("OpenCode's private server stopped during discovery. Check that OpenCode starts locally, then refresh models.", source);
            return failure;
        }
        if (result.OutputTruncated) return ModelDiscovery.Failed("OpenCode returned a truncated model list.", source);
        try
        {
            var models = ParseModels(result.Stdout);
            if (v2)
            {
                const string apiSource = "opencode api model.list";
                var metadata = await RunQuietAsync(detection, ["api", "model.list"], "model details", cancellationToken, 10, projectPath).ConfigureAwait(false);
                if (metadata.Succeeded && !metadata.OutputTruncated)
                {
                    try
                    {
                        var catalog = ParseCatalog(metadata.Stdout);
                        if (models.Count == 0 && catalog.Count > 0) return ModelDiscovery.From(catalog, apiSource, "");
                        var byId = catalog.ToDictionary(model => model.Id, StringComparer.Ordinal);
                        models = models.Select(model => byId.TryGetValue(model.Id, out var details)
                            ? details with { CostHint = model.CostHint } : model).ToArray();
                    }
                    catch (JsonException) { /* Optional metadata does not replace the native listing. */ }
                }
            }
            if (models.Count == 0 && result.Stdout.Trim().Length > 0)
                return ModelDiscovery.Failed("OpenCode returned an unreadable model list.", source);
            return ModelDiscovery.From(models, source, compatibilityDiagnostic.Length > 0 ? compatibilityDiagnostic
                : "OpenCode exposed no model routes for this workspace. Connect or enable a provider in OpenCode, verify that its model appears in the native list, then refresh in T-Rex.");
        }
        catch (JsonException) { return ModelDiscovery.Failed("OpenCode returned an unreadable model list.", source); }
    }

    internal static string CatalogCompatibilityDiagnostic(string nativeLog) => nativeLog.Split('\n').Any(line =>
        line.Contains("configuration normalization diagnostic", StringComparison.Ordinal)
        && line.Contains("path=$.provider.", StringComparison.Ordinal)
        && line.Contains("omitted unsupported legacy setting", StringComparison.Ordinal))
        ? "OpenCode exposed no model routes and reported unsupported legacy provider settings. Review the provider configuration for OpenCode 2, check that its endpoint is running and its required credentials are available, then refresh models."
        : "";

    // V2's models command waits for provider loading and has no --refresh flag.
    internal static string[] DiscoveryArguments(bool v2, bool refresh) => v2 ? ["models"] : refresh ? ["models", "--refresh"] : ["models"];

    private static int? MajorVersion(string version) =>
        VersionPattern().Match(version) is { Success: true } match && int.TryParse(match.Value.Split('.')[0], out var major)
            ? major : null;

    internal static IReadOnlyList<ModelInfo> ParseCatalog(string output)
    {
        using var document = JsonDocument.Parse(output);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array) throw new JsonException("No OpenCode model list.");
        var models = new List<ModelInfo>();
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var provider = Str(row, "providerID") ?? Str(row, "providerId");
            var id = Str(row, "id") ?? Str(row, "modelID");
            if (id is null || provider is null || !ModelName.IsSafeKey(provider)) continue;
            var fullId = id.StartsWith(provider + "/", StringComparison.Ordinal) ? id : provider + "/" + id;
            if (!ModelName.IsValidRoute(fullId)) continue;
            var local = provider.Equals("ollama", StringComparison.OrdinalIgnoreCase) && !OllamaAdapter.IsCloudModel(fullId);
            var variants = row.TryGetProperty("variants", out var entries) ? entries.ValueKind switch
            {
                JsonValueKind.Object => entries.EnumerateObject().Select(entry => entry.Name),
                JsonValueKind.Array => entries.EnumerateArray().Select(entry => entry.ValueKind == JsonValueKind.String ? entry.GetString()
                    : entry.ValueKind == JsonValueKind.Object ? Str(entry, "id") ?? Str(entry, "name") : null).OfType<string>(),
                _ => [],
            } : [];
            var limit = Obj(row, "limit");
            var vision = CatalogVision(row);
            models.Add(new()
            {
                Id = fullId, DisplayName = Str(row, "name") ?? id, Provider = provider,
                Location = local ? PrivacyKind.Local : PrivacyKind.Cloud,
                ContextWindow = limit is { } limits ? Num(limits, "context") : null,
                MaxOutputTokens = limit is { } outputLimits ? Num(outputLimits, "output") : null,
                Efforts = variants.Where(ModelName.IsSafeKey).Distinct(StringComparer.Ordinal).ToArray(), EffortLabel = "Variant",
                Vision = vision,
            });
        }
        if (data.GetArrayLength() > 0 && models.Count == 0) throw new JsonException("No recognized OpenCode models.");
        return models.DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>OpenCode config files that can declare custom provider endpoints: user-global, then project.</summary>
    public static IEnumerable<string> ConfigFiles(string? project)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".config", "opencode", "opencode.json");
        if (!string.IsNullOrEmpty(project))
        {
            yield return Path.Combine(project, "opencode.json");
            yield return Path.Combine(project, ".opencode", "opencode.json");
        }
    }

    /// <summary>
    /// Empty when the model needs no custom endpoint or that endpoint accepts connections. A model can be listed from
    /// configuration while its endpoint is down; OpenCode then retries without end, so say so before starting.
    /// Only reachability is tested (no request, no credentials sent).
    /// </summary>
    public static string EndpointProblem(string model, IEnumerable<string> configFiles, Func<Uri, bool>? reachable = null)
    {
        var slash = model.IndexOf('/');
        if (slash <= 0) return "";
        var provider = model[..slash];
        foreach (var file in configFiles)
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (!document.RootElement.TryGetProperty("provider", out var providers) || providers.ValueKind != JsonValueKind.Object
                    || !providers.TryGetProperty(provider, out var entry) || entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Object
                    || !options.TryGetProperty("baseURL", out var baseUrl) || baseUrl.ValueKind != JsonValueKind.String
                    || !Uri.TryCreate(baseUrl.GetString(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
                if ((reachable ?? Reachable)(uri)) return "";
                return $"The endpoint for provider \"{provider}\" ({uri.Scheme}://{uri.Authority}) is not reachable, so {model} cannot answer. Start that service or choose another model.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return "";
    }

    private static bool Reachable(Uri uri)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            return client.ConnectAsync(uri.Host, uri.Port).Wait(TimeSpan.FromMilliseconds(1200)) && client.Connected;
        }
        catch (Exception ex) when (ex is AggregateException or System.Net.Sockets.SocketException or InvalidOperationException) { return false; }
    }

    private static bool? CatalogVision(JsonElement row)
    {
        bool? ReadInput(JsonElement parent)
        {
            if (!parent.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Array) return null;
            return input.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String
                && item.GetString() is "image" or "images");
        }
        if (Obj(row, "capabilities") is { } capabilities && ReadInput(capabilities) is { } declared) return declared;
        if (Obj(row, "modalities") is { } modalities) return ReadInput(modalities);
        return null;
    }

    /// <summary>Parses 'opencode models': one "provider/model" per line. The "-free" suffix is OpenCode's own naming for its free models.</summary>
    internal static IReadOnlyList<ModelInfo> ParseModels(string output)
    {
        var models = new List<ModelInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var id = raw.Trim();
            if (id.Length == 0 || !id.Contains('/') || !ModelName.IsValidRoute(id) || !seen.Add(id)) continue;
            var provider = id[..id.IndexOf('/')];
            var local = provider == "ollama" && !OllamaAdapter.IsCloudModel(id);
            var free = provider == "opencode" && id.EndsWith("-free", StringComparison.OrdinalIgnoreCase);
            models.Add(new ModelInfo
            {
                Id = id, DisplayName = id[(id.IndexOf('/') + 1)..], Provider = provider == "opencode" ? "OpenCode Zen" : provider,
                Location = local ? PrivacyKind.Local : PrivacyKind.Cloud,
                CostHint = local ? "Local" : free ? "Free (OpenCode Zen)" : null,
            });
        }
        // Local first, then free, then the rest: the cheapest useful choice is on top.
        return models.OrderBy(model => model.Location == PrivacyKind.Local ? 0 : model.CostHint is not null ? 1 : 2).ThenBy(model => model.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Maps OpenCode's structured error event (type and HTTP status) to provider availability.
    /// Usage from 'opencode session export &lt;id&gt;' (info.tokens and info.cost). Live OpenCode 2.0.10 puts a byte-order mark before the JSON.
    /// </summary>
    internal static UsageReport? ParseSessionExportUsage(string output)
    {
        try
        {
            var start = output.IndexOf('{');
            if (start < 0) return null;
            using var document = JsonDocument.Parse(output[start..]);
            if (!document.RootElement.TryGetProperty("info", out var info) || !info.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object) return null;
            var cache = Obj(tokens, "cache");
            var cost = info.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number && c.GetDecimal() >= 0 ? c.GetDecimal() : (decimal?)null;
            return new UsageReport
            {
                InputTokens = Num(tokens, "input"), OutputTokens = Num(tokens, "output"), ReasoningTokens = Num(tokens, "reasoning"),
                CachedInputTokens = cache is { } read ? Num(read, "read") : null, CostUsd = cost, Source = "OpenCode (session record)", RawMetadata = ProviderUsage.NumericMetadata(tokens),
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Live OpenCode 2.0.10 quota refusal: {"type":"provider.quota","status":429,"message":"Free usage limit reached..."}.
    /// </summary>
    internal static ProviderFailure? StructuredFailure(string? type, long? status) => type switch
    {
        "provider.no-route" => new(AgentAvailabilityState.AdapterConfigurationError, "provider.no-route"),
        "session.interrupted" => new(AgentAvailabilityState.Disconnected, "session.interrupted"),
        "provider.quota" => new(AgentAvailabilityState.UsageExhausted, "provider.quota"),
        "provider.rate-limit" or "provider.rate_limit" => new(AgentAvailabilityState.RateLimited, type),
        "provider.auth" or "provider.unauthorized" => new(AgentAvailabilityState.AuthenticationRequired, type),
        _ when status is { } code and >= 400 and < 600 => AgentAvailability.HttpFailure((int)code, type ?? ""),
        _ => null,
    };

    /// <summary>
    /// A lost connection, as OpenCode (Bun) reports it. Captured from OpenCode 2.0.10 with the network unreachable:
    /// {"type":"error","sessionID":"","error":{"type":"unknown","message":"Transport"}}. Bun's own fetch errors are included.
    /// </summary>
    internal static bool IsConnectionLoss(string? type, string? message) =>
        type is "provider.network" or "network"
        || message is { Length: > 0 } && System.Text.RegularExpressions.Regex.IsMatch(message,
            @"^\s*Transport\s*$|\b(?:ECONNREFUSED|ECONNRESET|ENOTFOUND|ETIMEDOUT|EAI_AGAIN|ENETUNREACH|EHOSTUNREACH|ConnectionRefused|ConnectionClosed|FailedToOpenSocket)\b"
            + @"|Unable to connect|socket connection was closed unexpectedly|fetch failed|network (?:error|is unreachable)|getaddrinfo",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    /// <summary>The longest OpenCode may print nothing. Every JSON line counts as activity, so a quiet stretch this long means it is stuck.</summary>
    internal static TimeSpan SilenceLimit { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// OpenCode can print its last step_finish (reason "stop") and then never exit (upstream issue anomalyco/opencode #44901).
    /// After the final event it gets this long to exit on its own; then T-Rex ends it and keeps the finished answer.
    /// </summary>
    internal static TimeSpan ExitGrace { get; set; } = TimeSpan.FromSeconds(5);

    private static bool IsSessionId(string? id) => id is { Length: > 4 and <= 128 }
        && System.Text.RegularExpressions.Regex.IsMatch(id, "^ses_[A-Za-z0-9]+$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(50));

    internal static List<string> BuildArguments(AgentInvocation invocation, bool v2 = false)
    {
        var args = new List<string> { "run", "--format", "json" };
        if (ModelName.IsValidRoute(invocation.Model))
        {
            var model = invocation.Model!;
            if (v2 && ModelName.IsSafeKey(invocation.Effort)) model += "#" + invocation.Effort;
            else if (ModelName.IsSafeKey(invocation.Effort)) args.AddRange(["--variant", invocation.Effort!]);
            args.AddRange(["--model", model]);
        }
        // Read-only turns use OpenCode's built-in read-only "plan" agent.
        if (!invocation.AllowWrites) args.AddRange(["--agent", "plan"]);
        else if (invocation.AllowCommands) args.Add("--auto");
        // A call cut off by a lost connection continues its own OpenCode session, so finished steps are not repeated.
        if (IsSessionId(invocation.ResumeSessionId)) args.AddRange(["--session", invocation.ResumeSessionId]);
        foreach (var file in invocation.Attachments.SelectMany(Trex.Core.Attachments.AttachmentService.ReadableFiles)) args.AddRange(["--file", file]);
        return args;
    }

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (ModelSelection.InvocationProblem(this, invocation.Model, invocation.Effort) is { Length: > 0 } problem)
            return ModelSelection.ConfigurationError(problem);
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "OpenCode is not installed.", FallbackEligible = true };
        var version = MajorVersion(detection.Version);
        if (version is null)
        {
            var probe = await RunQuietAsync(detection, ["--version"], "version", cancellationToken, 5).ConfigureAwait(false);
            if (!probe.Succeeded) return FailureFrom(probe with { Stdout = "", Stderr = "" },
                FirstMeaningfulLine(probe.Stderr) ?? "OpenCode could not complete its version check.") with { FailureStage = "Provider preflight" };
            version = MajorVersion(probe.Stdout + "\n" + probe.Stderr);
            if (version is null) return ModelSelection.ConfigurationError("OpenCode version could not be verified.");
        }
        var text = new StringBuilder();
        string? error = null;
        string? errorType = null;
        long? errorStatus = null;
        var uncertainTool = false;
        var commands = new HashSet<string>(StringComparer.Ordinal);
        UsageReport? usage = null;
        string? sessionId = null;
        ProcessHandle? handle = null;
        var finalEvent = "";
        var finalEventAt = System.Diagnostics.Stopwatch.StartNew();
        void FinishAfter(string reason)
        {
            // The turn is over: give OpenCode a short grace period to exit, then end it. The answer already received is kept.
            if (finalEvent.Length > 0 || handle is not { } running) return;
            finalEvent = reason;
            finalEventAt.Restart();
            _ = Task.Delay(ExitGrace).ContinueWith(_ =>
            {
                try { running.KillAfterProtocolTermination(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
            }, TaskScheduler.Default);
        }
        var run = await Runner.RunAsync(new ProcessRequest
        {
            // Exempt from the allowlist on purpose: the agent CLI needs the user's own sign-in and provider variables (see ClaudeCodeAdapter).
            Environment = Platform.ChildEnvironment(),
            FileName = detection.Path,
            Arguments = BuildArguments(invocation, version >= 2),
            WorkingDirectory = invocation.WorkingDirectory,
            StdinText = WithSkills(invocation.Prompt, invocation.Skills),
            Timeout = invocation.Timeout,
            SilenceLimit = SilenceLimit,
            Label = $"OpenCode {invocation.Label}",
            OnStarted = started => { handle = started; invocation.OnProcessStarted?.Invoke(started.Pid); },
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } evt) return;
                var part = Obj(evt, "part");
                sessionId ??= Str(evt, "sessionID");
                switch (Str(evt, "type"))
                {
                    case "step_start":
                        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "OpenCode is working") { NativeType = "provider_step_started" });
                        break;
                    case "text" when part is { } p && Str(p, "text") is { } chunk:
                        // Only the explicit answer text; "reasoning" parts are never used.
                        text.Append(chunk);
                        invocation.OnResponseText?.Invoke(chunk);
                        break;
                    case "tool_use" when part is { } p:
                        var state = Obj(p, "state");
                        var input = state is { } details ? Obj(details, "input") : null;
                        var target = input is { } i ? Str(i, "filePath") ?? Str(i, "path") ?? Str(i, "command") ?? Str(i, "pattern") ?? Str(i, "url") ?? "" : "";
                        var toolName = Str(p, "tool") ?? "";
                        var nativeId = Str(p, "id") ?? Str(p, "callID") ?? "";
                        var terminal = toolName is "shell" or "bash";
                        var read = toolName is "read" or "list" or "glob" or "grep";
                        uncertainTool |= !read;
                        var url = Uri.TryCreate(input is { } urlInput ? Str(urlInput, "url") : null, UriKind.Absolute, out var parsed) ? parsed : null;
                        if (!terminal || nativeId.Length == 0 || commands.Add(nativeId))
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, $"{toolName}{(target.Length > 0 ? ": " + Redactor.Redact(target.Length > 120 ? target[..117] + "..." : target) : "")}")
                            {
                                Surface = terminal ? AgentSurface.Terminal : url is not null ? AgentSurface.Browser : AgentSurface.Activity,
                                EventKind = terminal ? Trex.Core.Sessions.RuntimeEventKind.CommandStarted : read ? Trex.Core.Sessions.RuntimeEventKind.FileRead : null,
                                Id = nativeId, NativeType = toolName, Url = url, WorkingDirectory = invocation.WorkingDirectory,
                                Command = terminal ? target : "", Path = read ? target : "",
                            });
                        if (terminal && state is { } observed && Str(observed, "status") is "completed" or "error")
                        {
                            var exit = Obj(observed, "metadata") is { } metadata ? Num(metadata, "exit") : null;
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, "OpenCode command completed")
                            {
                                EventKind = Trex.Core.Sessions.RuntimeEventKind.CommandCompleted, Surface = AgentSurface.Terminal,
                                Id = nativeId, NativeType = toolName, Command = target, WorkingDirectory = invocation.WorkingDirectory,
                                State = Str(observed, "status") == "completed" ? "Completed" : "Failed",
                                ExitCode = exit is >= int.MinValue and <= int.MaxValue ? (int?)exit : null,
                            });
                        }
                        break;
                    case "step_finish" when part is { } finished:
                        // "stop" ends the turn; "tool-calls" means another step follows.
                        if (Str(finished, "reason") is "stop" or "end_turn" or "length") FinishAfter("final step_finish (" + Str(finished, "reason") + ")");
                        if (Obj(finished, "tokens") is not { } tokens) break;
                        var cache = Obj(tokens, "cache");
                        usage = UsageReport.Combine(usage, new UsageReport
                        {
                            InputTokens = Num(tokens, "input"), OutputTokens = Num(tokens, "output"),
                            CachedInputTokens = cache is { } c ? Num(c, "read") : null, ReasoningTokens = Num(tokens, "reasoning"),
                            CostUsd = finished.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.GetDecimal() >= 0 ? cost.GetDecimal() : null, Source = "OpenCode", RawMetadata = ProviderUsage.NumericMetadata(tokens),
                        });
                        break;
                    case "error":
                        if (Obj(evt, "error") is { } e)
                        {
                            errorType = Str(e, "type") ?? Str(e, "name");
                            errorStatus = Num(e, "status") ?? (Obj(e, "data") is { } statusData ? Num(statusData, "statusCode") ?? Num(statusData, "status") : null);
                            error = Str(e, "message") ?? (Obj(e, "data") is { } d ? Str(d, "message") : null) ?? "OpenCode reported a structured error.";
                        }
                        else error = Str(evt, "message") ?? "OpenCode reported an error.";
                        FinishAfter("error event");
                        break;
                }
            },
        }, cancellationToken).ConfigureAwait(false);

        // OpenCode 2.x prints no step_finish tokens in its JSON stream. It records them per session, so read them back from there.
        // The reply is already complete, so this read is capped at 5 s. Measured on this computer it timed out at 20.3 s after a finished reply,
        // which made every answer arrive 20 s late for the sake of a token count.
        if (usage is null && sessionId is { Length: > 0 } && run.Pid > 0)
        {
            var export = await RunQuietAsync(detection, ["session", "export", sessionId], "session usage", CancellationToken.None, 5, invocation.WorkingDirectory).ConfigureAwait(false);
            if (export.Succeeded) usage = ParseSessionExportUsage(export.Stdout);
        }
        var answer = text.ToString().Trim();
        var graceStop = run.HostTermination == "protocol_shutdown_grace";
        var endReason = EndReasonFor(run, finalEvent);
        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "OpenCode ended: " + endReason)
        {
            NativeType = "provider_end_reason",
            Detail = $"End reason: {endReason}. Process outcome: {run.Outcome}; exit code: {run.ExitCode?.ToString() ?? "none"}; elapsed: {run.Duration.TotalSeconds:F1}s"
                + (finalEvent.Length > 0 ? $"; after the final event: {finalEventAt.Elapsed.TotalSeconds:F1}s" : "") + (sessionId is { Length: > 0 } ? "; OpenCode session: " + sessionId : "") + ".",
        });
        // The finished answer is kept when OpenCode printed its final step and then had to be stopped because it did not exit.
        if (error is null && answer.Length > 0 && (run.Outcome == ProcessOutcome.Ok || graceStop && run.Outcome == ProcessOutcome.ExitNonZero))
        {
            RecordVerified(detection.Version);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = answer, Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                ProcessOutcome = run.Outcome, HostTermination = run.HostTermination, StreamsIncomplete = run.StreamsIncomplete, SideEffectsPossible = uncertainTool,
                ProviderSessionId = sessionId ?? "", EndReason = endReason };
        }
        var connectionLost = error is not null && IsConnectionLoss(errorType, error);
        var failure = FailureFrom(run with { Stdout = "", Stderr = "" }, error ?? FirstMeaningfulLine(run.Stderr));
        var signal = connectionLost ? new ProviderFailure(AgentAvailabilityState.Disconnected, "connection_lost")
            : run.Outcome is ProcessOutcome.Ok or ProcessOutcome.ExitNonZero ? StructuredFailure(errorType, errorStatus) : null;
        if (connectionLost) failure = failure with { Reason = "The connection was lost while OpenCode was working (" + error + "). The work so far is kept." };
        return failure with { Usage = usage, Failure = signal ?? failure.Failure, ProviderSessionId = sessionId ?? "", EndReason = endReason,
            Reason = errorType == "provider.no-route" && signal is not null
                ? failure.Reason + " Refresh models in T-Rex and select a route supported by your OpenCode catalog." : failure.Reason,
            SideEffectsPossible = uncertainTool || run.StreamsIncomplete,
            // Quota, rate-limit and sign-in refusals move the work to another agent; a missing route or an interrupted session does not.
            FallbackEligible = failure.FallbackEligible && signal?.State is not (AgentAvailabilityState.AdapterConfigurationError or AgentAvailabilityState.Disconnected)
                && !uncertainTool && !run.StreamsIncomplete,
            FailureStage = error is not null ? "Provider session" : run.Pid > 0 ? "Process exit" : "Process launch" };
    }

    internal static string EndReasonFor(ProcessResult run, string finalEvent) => run.HostTermination switch
    {
        "protocol_shutdown_grace" => $"stopped by T-Rex {ExitGrace.TotalSeconds:0} s after the {finalEvent} because OpenCode did not exit",
        "silence_deadline" => $"silence limit ({SilenceLimit.TotalMinutes:0} minutes without output)",
        "process_deadline" => "time limit",
        "request_cancellation" or "runner_shutdown" => "cancelled",
        _ when run.Outcome == ProcessOutcome.Ok => "clean exit",
        _ when run.Outcome == ProcessOutcome.ExitNonZero => $"exit code {run.ExitCode?.ToString() ?? "unknown"}",
        _ => run.Outcome.ToString(),
    };
}
