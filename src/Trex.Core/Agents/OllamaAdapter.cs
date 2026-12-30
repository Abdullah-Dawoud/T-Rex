using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Platform;

namespace Trex.Core.Agents;

/// <summary>
/// Local models through the Ollama HTTP API (<c>/api/chat</c>, <c>/api/tags</c>).
/// A model that reports tool support can list, read and change project files
/// through <see cref="OllamaFileTools"/>; any other model answers with text only.
/// It cannot run commands. When the installed server on this computer is not running, T-Rex starts it in the background
/// (<c>ollama serve</c>), so the Ollama app does not have to be open. T-Rex never installs Ollama.
/// </summary>
public sealed partial class OllamaAdapter : IAgentAdapter, IAccountUsageSource
{
    /// <summary>Local models have no account quota. Tokens from T-Rex runs are shown per model.</summary>
    public Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        Task.FromResult(new AccountUsage { Origin = UsageOrigin.LocalRuntime, Plan = "Local", Source = "Ollama on this computer",
            Message = "Runs on this computer: no account quota or usage limit." });

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly Func<string?> _defaultModel;

    public OllamaAdapter(Func<string?>? defaultModel = null) { _defaultModel = defaultModel ?? (() => null); }

    public string Id => "ollama";
    public string Name => "Ollama";
    public string Provider => "Ollama (local)";
    public string Description => "Private local models. Models with tool support can read and edit project files; no commands.";
    public ImageTransportKind ImageTransport => ImageTransportKind.HttpImagePayload;
    public AdapterStability Stability => AdapterStability.Beta;
    public IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.WriteFiles, Capability.Planning, Capability.CodeReview, Capability.Documents, Capability.Images, Capability.Skills };
    public bool CanWriteFiles => true;
    /// <summary>Small local models do not hold T-Rex's planning format reliably, so another agent leads when there is one.</summary>
    public bool FollowsPlanningProtocol => false;
    public bool CanEnforceReadOnly => true;
    public double CharsPerToken => 2.2;
    public int PromptOverheadTokens => 256;
    public IReadOnlySet<OsKind> SupportedPlatforms { get; } = new HashSet<OsKind> { OsKind.Windows, OsKind.MacOS, OsKind.Linux };
    public int MaxConcurrentRuns => 1;
    public ModelSettingsSupport ModelSettings { get; } = new()
    {
        SupportsTemperature = true, SupportsContextWindowSelection = true, SupportsVision = true,
        Source = "Ollama /api/chat: model, options.temperature, options.num_ctx; images for vision models.",
    };

    /// <summary>Ollama's ":cloud" models run on Ollama's servers, not on this computer.</summary>
    public static bool IsCloudModel(string? model) => model is not null && CloudModel().IsMatch(model);

    [GeneratedRegex(@"(?i)(:|-)cloud\b")]
    private static partial Regex CloudModel();

    public PrivacyKind PrivacyFor(string? model) => !Endpoint().IsLoopback || IsCloudModel(model) ? PrivacyKind.Cloud : model is null ? PrivacyKind.Mixed : PrivacyKind.Local;
    public string DataDestination(string? model) => IsCloudModel(model) ? "Ollama cloud via " + Endpoint().GetLeftPart(UriPartial.Authority)
        : Endpoint().IsLoopback ? "This computer (Ollama at " + Endpoint().GetLeftPart(UriPartial.Authority) + ")" : "Remote Ollama: " + Endpoint().GetLeftPart(UriPartial.Authority);

    public static Uri Endpoint() => Endpoint(Environment.GetEnvironmentVariable("OLLAMA_HOST"));

    /// <summary>
    /// The Ollama address for an OLLAMA_HOST value. Ollama's port 11434 is added only to an HTTP address (or a bare host) written without
    /// a port; an HTTPS address without a port, such as a reverse proxy, keeps the scheme's own port 443.
    /// </summary>
    internal static Uri Endpoint(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return new Uri("http://127.0.0.1:11434/");
        host = host.Trim();
        if (!host.Contains("://", StringComparison.Ordinal)) host = "http://" + host;
        var uri = new UriBuilder(host);
        if (uri.Host is "0.0.0.0" or "::" or "[::]") uri.Host = "127.0.0.1";
        if (!HasExplicitPort(host) && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) uri.Port = 11434;
        uri.Path = "/";
        return uri.Uri;
    }

    /// <summary>True when the address names a port after its host ("host:8080", "[::1]:8080").</summary>
    private static bool HasExplicitPort(string address)
    {
        var authority = address[(address.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var end = authority.IndexOfAny(['/', '?', '#']);
        if (end >= 0) authority = authority[..end];
        if (authority.LastIndexOf('@') is var at and >= 0) authority = authority[(at + 1)..];
        var colon = authority.LastIndexOf(':');
        return colon >= 0 && colon > authority.LastIndexOf(']') && colon < authority.Length - 1
            && authority[(colon + 1)..].All(char.IsAsciiDigit);
    }

    public AgentDetection Detect(IPlatformService platform)
    {
        var path = ToolLocator.Locate(platform, Id, ["ollama"]);
        return new AgentDetection
        {
            Id = Id, Name = Name, Path = path ?? Endpoint().ToString(),
            Status = path is null ? AgentStatus.NotInstalled : AgentStatus.Available,
            Reason = path is null ? "Ollama is not installed." : "",
        };
    }

    /// <summary>
    /// Only the installed program at Ollama's own default local address is started. Another address or port is a server the user
    /// runs themselves.
    /// </summary>
    internal static bool MayStartServer(Uri endpoint, string path) => endpoint.IsLoopback && endpoint.Port == 11434
        && Path.GetFileNameWithoutExtension(path).Equals("ollama", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    private static readonly SemaphoreSlim Starting = new(1);

    private static async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await Http.GetAsync(new Uri(Endpoint(), "api/version"), timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested) { return false; }
    }

    /// <summary>Starts the local server without a window when it is not answering, and waits briefly until it does.</summary>
    internal static async Task StartServerAsync(string path, CancellationToken cancellationToken)
    {
        if (!MayStartServer(Endpoint(), path)) return;
        await Starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await AnswersAsync(cancellationToken).ConfigureAwait(false)) return;
            try
            {
                using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, "serve") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(path)! });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return; }
            for (var attempt = 0; attempt < 40; attempt++)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                if (await AnswersAsync(cancellationToken).ConfigureAwait(false)) return;
            }
        }
        finally { Starting.Release(); }
    }

    /// <summary>
    /// Ollama answering with no downloaded models is a first-run setup state, not a failure: nothing was tried and
    /// refused. It reports the same status as a model adapter with no provider configured, so the Diagnostics page
    /// keeps its strongest word, Broken, for an agent that was tried and did not work.
    /// </summary>
    internal static AgentDetection NoModels(AgentDetection detection, string version) =>
        detection with
        {
            Status = AgentStatus.AuthRequired,
            Version = version,
            Reason = "Ollama is running but has no models. Download one in Ollama (for example: ollama pull qwen2.5-coder:7b).",
            CheckedAt = DateTimeOffset.UtcNow,
        };

    public async Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        await StartServerAsync(detection.Path, cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var document = await GetJsonAsync("api/version", timeout.Token).ConfigureAwait(false);
            var version = document.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var models = await ListModelsAsync(detection, cancellationToken).ConfigureAwait(false);
            if (models.Count == 0)
                return NoModels(detection, version);
            return detection with { Status = AgentStatus.Supported, Version = version, Reason = "", CheckedAt = DateTimeOffset.UtcNow };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            return detection with
            {
                Status = detection.Status == AgentStatus.NotInstalled ? AgentStatus.NotInstalled : AgentStatus.Broken,
                Reason = detection.Status == AgentStatus.NotInstalled ? detection.Reason : "Ollama is installed but not running. Start the Ollama app, then check again.",
                CheckedAt = DateTimeOffset.UtcNow,
            };
        }
    }

    public AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Manual,
        OfficialUrl = "https://ollama.com/download",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "Download and run OllamaSetup.exe from ollama.com/download",
            [OsKind.MacOS] = "Download the Ollama app from ollama.com/download",
            [OsKind.Linux] = "curl -fsSL https://ollama.com/install.sh | sh      (uses sudo)",
        },
        WhatGetsInstalled = "The Ollama app and its local model server. Models are downloaded separately (several GB each).",
        SizeHint = "app about 1 GB; each model several GB",
        AdminNote = "Windows and macOS: your user only. Linux: the official script uses sudo.",
        AccountNote = "Local models need no account and keep everything on this computer. Models named '...:cloud' run on Ollama's servers.",
        LoginArguments = null,
        LoginInstructions = "Local models need no sign-in.",
        LoginDocsUrl = "https://ollama.com/download",
    };

    public bool PassiveAuthCheck => true;

    public Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthCheck(AuthState.NotRequired, "", "Local"));

    public async Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        const string source = "Ollama /api/tags";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await Http.GetAsync(new Uri(Endpoint(), "api/tags"), timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var models = new List<ModelInfo>();
            // /api/show reports each model's capabilities (vision, tools, thinking) and context length.
            models.AddRange(await EnrichAllAsync(ParseTags(json), EnrichAsync, EnrichDeadline, cancellationToken).ConfigureAwait(false));
            return ModelDiscovery.From(models, source + " and /api/show", "Ollama is running but has no models. Download one, for example: ollama pull qwen2.5-coder:7b");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ModelDiscovery.Offline("Ollama is not reachable. Start the Ollama app, then refresh.", source);
        }
        catch (JsonException) { return ModelDiscovery.Failed("Ollama sent a model list T-Rex cannot read.", source); }
    }

    /// <summary>The whole /api/show pass ends within this time; a model not enriched by then is listed without its details.</summary>
    internal static readonly TimeSpan EnrichDeadline = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Enriches every model, four at a time, within one overall deadline. A model whose details have not arrived by then keeps the
    /// tags entry, so a slow endpoint or a long model list still returns a full list in bounded time.
    /// </summary>
    internal static async Task<IReadOnlyList<ModelInfo>> EnrichAllAsync(IEnumerable<ModelInfo> models, Func<ModelInfo, CancellationToken, Task<ModelInfo>> enrich,
        TimeSpan deadline, CancellationToken cancellationToken)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bound.CancelAfter(deadline);
        using var details = new SemaphoreSlim(4);
        return await Task.WhenAll(models.Select(async model =>
        {
            try
            {
                await details.WaitAsync(bound.Token).ConfigureAwait(false);
                try { return await enrich(model, bound.Token).WaitAsync(bound.Token).ConfigureAwait(false); }
                finally { details.Release(); }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return model; }
        })).ConfigureAwait(false);
    }

    private static async Task<ModelInfo> EnrichAsync(ModelInfo model, CancellationToken cancellationToken)
    {
        try
        {
            var capabilities = await ShowAsync(model.Id, cancellationToken).ConfigureAwait(false);
            return capabilities is { } show ? ApplyShow(model, show) : model;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested) { return model; }
    }

    private static async Task<string?> ShowAsync(string model, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var response = await Http.PostAsync(new Uri(Endpoint(), "api/show"), JsonContent.Create(new { model }), timeout.Token).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false) : null;
    }

    /// <summary>Adds the capabilities and context length that Ollama's /api/show reports.</summary>
    internal static ModelInfo ApplyShow(ModelInfo model, string showJson)
    {
        using var document = JsonDocument.Parse(showJson);
        var root = document.RootElement;
        var capabilities = root.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array
            ? caps.EnumerateArray().Select(item => item.GetString() ?? "").ToHashSet() : null;
        long? context = null;
        if (root.TryGetProperty("model_info", out var info) && info.ValueKind == JsonValueKind.Object)
            foreach (var property in info.EnumerateObject())
                if (property.Name.EndsWith(".context_length", StringComparison.Ordinal) && property.Value.TryGetInt64(out var length)) context = length;
        return model with
        {
            Vision = capabilities is null ? model.Vision : capabilities.Contains("vision"),
            Tools = capabilities is null ? model.Tools : capabilities.Contains("tools"),
            Reasoning = capabilities is null ? model.Reasoning : capabilities.Contains("thinking"),
            ContextWindow = context ?? model.ContextWindow,
            Capabilities = capabilities?.Order().ToList() ?? model.Capabilities,
        };
    }

    /// <summary>Parses Ollama's /api/tags answer. Size and family come from Ollama; nothing is added.</summary>
    internal static IReadOnlyList<ModelInfo> ParseTags(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
        var list = new List<ModelInfo>();
        foreach (var model in models.EnumerateArray())
        {
            if (!model.TryGetProperty("name", out var nameValue) || nameValue.GetString() is not { Length: > 0 } name) continue;
            var details = model.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
            string? Detail(string key) => details.ValueKind == JsonValueKind.Object && details.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var parts = new[] { Detail("family"), Detail("parameter_size"), Detail("quantization_level") }.Where(part => part is { Length: > 0 });
            var cloud = IsCloudModel(name);
            list.Add(new ModelInfo
            {
                Id = name, DisplayName = name, Provider = "Ollama", Description = string.Join(" · ", parts),
                Location = cloud ? PrivacyKind.Cloud : PrivacyKind.Local, CostHint = cloud ? null : "Local",
                Availability = cloud ? "Runs on Ollama's servers" : "Downloaded on this computer",
            });
        }
        return list.OrderBy(model => model.Location == PrivacyKind.Cloud).ThenBy(model => model.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await GetJsonAsync("api/tags", cancellationToken).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
            return models.EnumerateArray().Select(model => model.TryGetProperty("name", out var name) ? name.GetString() : null)
                .OfType<string>().OrderBy(IsCloudModel).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { return []; }
    }

    private static async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(new Uri(Endpoint(), path), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The context asked for when files are in play. Ollama's own default (often 4,096 tokens) cuts off tool results.</summary>
    internal const int ToolContextTokens = 16_384;
    private const int MaxToolTurns = 24;

    public async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        await StartServerAsync(detection.Path, cancellationToken).ConfigureAwait(false);
        var model = invocation.Model is { Length: > 0 } requested ? requested : _defaultModel();
        var folder = invocation.WorkingDirectory;
        var hasFolder = folder.Length > 0 && Directory.Exists(folder);
        var toolSupport = false;
        long? modelContext = null;
        if (string.IsNullOrWhiteSpace(model))
        {
            var local = (await ListModelsAsync(detection, cancellationToken).ConfigureAwait(false)).Where(name => !IsCloudModel(name)).ToList();
            // Automatic prefers a local model that can use tools, and among those one without a reasoning pass, which is slow on
            // ordinary computers and often answers instead of calling the tool.
            if (hasFolder)
                foreach (var name in local)
                {
                    var info = await DescribeAsync(name, cancellationToken).ConfigureAwait(false);
                    if (info?.Tools != true || toolSupport && info.Reasoning == true) continue;
                    (model, toolSupport, modelContext) = (name, true, info.ContextWindow);
                    if (info.Reasoning != true) break;
                }
            if (string.IsNullOrWhiteSpace(model)) model = local.FirstOrDefault();
        }
        else if (hasFolder && await DescribeAsync(model, cancellationToken).ConfigureAwait(false) is { } described)
            (toolSupport, modelContext) = (described.Tools == true, described.ContextWindow);
        if (string.IsNullOrWhiteSpace(model))
            return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "No local Ollama model is available.", FallbackEligible = true };

        var canWrite = invocation.AllowWrites && !invocation.WritesSwitchedOff && !invocation.RecoveryReadOnly;
        var files = toolSupport && hasFolder ? new OllamaFileTools(folder, canWrite) : null;
        var options = Options(invocation);
        var skills = SkillText(invocation);
        // Skill instructions and tool results do not fit Ollama's default context, which is cut off without a warning.
        if ((files is not null || skills.Length > 0) && invocation.ContextWindow is null)
            (options ??= [])["num_ctx"] = (int)Math.Min(ToolContextTokens, modelContext ?? ToolContextTokens);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(invocation.Timeout);
        var command = $"POST {Endpoint()}api/chat (model {model})";
        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, $"Ollama is answering with {model}"));
        var text = new StringBuilder();
        var reportedModel = "";
        UsageReport? usage = null;
        AgentRunResult Stopped(RunOutcome outcome, string reason, bool fallback = false) => new()
        {
            Outcome = outcome, Reason = reason, FallbackEligible = fallback && files?.Changed != true, SideEffectsPossible = files?.Changed == true,
            Usage = usage, ReportedModel = reportedModel, CommandLine = command, Duration = DateTimeOffset.UtcNow - started,
        };
        try
        {
            var system = HostIdentity.For(this, model) + (files is null ? "" : "\nYou can work on the project files with the tools provided. "
                + (canWrite ? "write_file and replace_text make the changes a request asks for; describing one changes nothing. "
                    : "This run is read-only. ")
                + "There are no commands here. A change is real when a tool confirmed it.");
            var messages = new List<object>
            {
                new { role = "system", content = system },
                // The identity text says the context itself grants no tools or writes. A small model reads that as "you have none", so
                // with file tools it stays in the system message only, ahead of what this run may do.
                new { role = "user", content = (files is null ? invocation.Prompt : invocation.Prompt.Replace(HostIdentity.For(this, invocation.Model), "").Trim()) + skills, images = await ImagesForAsync(model, invocation, timeout.Token).ConfigureAwait(false) },
            };
            for (var turn = 0; ; turn++)
            {
                if (turn == MaxToolTurns) return Stopped(RunOutcome.Failed, $"Ollama did not finish within {MaxToolTurns} tool steps.");
                var body = new Dictionary<string, object?> { ["model"] = model, ["stream"] = true, ["options"] = options, ["messages"] = messages };
                if (files is not null) body["tools"] = files.Definitions();
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Endpoint(), "api/chat")) { Content = JsonContent.Create(body) };
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    // Refused on the first turn: no tool ran and no file was touched, so there is nothing to inspect.
                    return Stopped(turn == 0 ? RunOutcome.StartFailed : RunOutcome.Failed, $"Ollama returned HTTP {(int)response.StatusCode}.", fallback: true)
                        with { Failure = await ProviderHttpFailure.ReadAsync(response, timeout.Token) };
                text.Clear();
                var calls = new List<JsonElement>();
                await using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var reportedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    while (await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
                    {
                        if (line.Length == 0) continue;
                        // A long reply arrives in many pieces. Saying so keeps a slow but working model from being stopped as silent.
                        if (System.Diagnostics.Stopwatch.GetElapsedTime(reportedAt) > TimeSpan.FromSeconds(30))
                        {
                            reportedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, $"Ollama is still writing with {model}"));
                        }
                        using var chunk = JsonDocument.Parse(line);
                        var root = chunk.RootElement;
                        if (root.TryGetProperty("model", out var reported) && reported.ValueKind == JsonValueKind.String) reportedModel = Trex.Core.Runtime.Redactor.Redact(reported.GetString() ?? "");
                        if (root.TryGetProperty("error", out var error)) return Stopped(RunOutcome.Failed, "Ollama: " + error.GetString(), fallback: text.Length == 0);
                        // "thinking" is the model's internal reasoning and is never used or shown.
                        if (root.TryGetProperty("message", out var message))
                        {
                            if (message.TryGetProperty("content", out var content)) text.Append(content.GetString());
                            if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                                calls.AddRange(toolCalls.EnumerateArray().Select(call => call.Clone()));
                        }
                        if (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
                        {
                            usage = UsageReport.Combine(usage, new UsageReport
                            {
                                InputTokens = root.TryGetProperty("prompt_eval_count", out var p) && p.TryGetInt64(out var pv) ? pv : null,
                                OutputTokens = root.TryGetProperty("eval_count", out var e) && e.TryGetInt64(out var ev) ? ev : null,
                                CostUsd = null, Source = "Ollama", RawMetadata = ProviderUsage.NumericMetadata(root),
                            });
                        }
                    }
                }

                if (invocation.Model is { Length: > 0 } explicitModel && reportedModel.Length > 0 && !SameModelTag(explicitModel, reportedModel))
                    return Stopped(RunOutcome.Failed, "Ollama returned a different model than requested. The reply was discarded.");

                if (files is null) break;
                var written = calls.Count == 0 ? WrittenCall(StripThinking(text.ToString())) : null;
                if (written is { } single) calls.Add(single);
                if (calls.Count == 0) break;
                messages.Add(new { role = "assistant", content = written is null ? text.ToString() : "", tool_calls = calls });
                foreach (var call in calls)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    var function = call.ValueKind == JsonValueKind.Object && call.TryGetProperty("function", out var f) ? f : default;
                    var name = function.ValueKind == JsonValueKind.Object && function.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var arguments = function.ValueKind == JsonValueKind.Object && function.TryGetProperty("arguments", out var a) ? a : default;
                    messages.Add(new { role = "tool", tool_name = name, content = files.Run(name, arguments, invocation.OnActivity) });
                }
            }
        }
        catch (OperationCanceledException)
        {
            var cancelled = cancellationToken.IsCancellationRequested;
            return Stopped(cancelled ? RunOutcome.Cancelled : RunOutcome.TimedOut, cancelled ? "Cancelled by user." : "Ollama did not finish in time.");
        }
        catch (HttpRequestException ex)
        {
            return Stopped(RunOutcome.Unavailable, "Ollama is not reachable: " + ex.Message, fallback: true);
        }
        catch (JsonException ex)
        {
            return Stopped(RunOutcome.Failed, "Ollama sent an unreadable reply: " + ex.Message, fallback: text.Length == 0);
        }

        var answer = StripThinking(text.ToString()).Trim();
        var result = answer.Length == 0
            ? Stopped(RunOutcome.NoResult, "Ollama returned an empty answer.", fallback: true)
            : Stopped(RunOutcome.Ok, "") with { Text = answer };
        return result;
    }

    /// <summary>The selected skills' instructions. Ollama has no skill format of its own, so they travel in the message.</summary>
    private static string SkillText(AgentInvocation invocation)
    {
        var text = new StringBuilder();
        foreach (var skill in invocation.Skills.Take(8))
        {
            var path = Path.Combine(skill.Folder, "SKILL.md");
            var instructions = skill.InlineInstructions ?? (File.Exists(path) ? File.ReadAllText(path) : "");
            if (instructions.Length == 0) continue;
            text.Append("\n\nFollow this skill the user selected: ").Append(skill.Name).Append('\n')
                .Append(instructions.Length > 12000 ? instructions[..12000] : instructions);
        }
        return text.ToString();
    }

    /// <summary>Some local models write a tool call as JSON text instead of using the tool field. Only a listed tool counts.</summary>
    internal static JsonElement? WrittenCall(string reply)
    {
        var text = reply.Trim();
        if (text.StartsWith("<tool_call>", StringComparison.Ordinal)) text = text.Replace("<tool_call>", "").Replace("</tool_call>", "").Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.IndexOf('\n') is var first and > 0)
            text = text[(first + 1)..^3].Trim();
        if (!text.StartsWith('{') || !text.EndsWith('}')) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (!root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || !OllamaFileTools.Names.Contains(name.GetString()!)
                || !root.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Object) return null;
            return JsonSerializer.SerializeToElement(new { function = new { name = name.GetString(), arguments } });
        }
        catch (JsonException) { return null; }
    }

    private static async Task<ModelInfo?> DescribeAsync(string model, CancellationToken cancellationToken)
    {
        try
        {
            return await ShowAsync(model, cancellationToken).ConfigureAwait(false) is { } show ? ApplyShow(new ModelInfo { Id = model }, show) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested) { return null; }
    }

    internal static bool SameModelTag(string requested, string reported)
    {
        // Ollama reports a model from its default library by its short name, so "library/qwen2.5:7b" (or the full registry path) is
        // compared as "qwen2.5:7b". Other namespaces stay: "vendor/model" is a different model from "model".
        static string Normalize(string name)
        {
            foreach (var prefix in new[] { "registry.ollama.ai/library/", "library/" })
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { name = name[prefix.Length..]; break; }
            return name[(name.LastIndexOf('/') + 1)..].Contains(':') ? name : name + ":latest";
        }
        return Normalize(requested).Equals(Normalize(reported), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Attached images (and video frames), base64-encoded, only for models that report vision. Null otherwise.</summary>
    /// <summary>Ollama's documented model options; null when the user kept the model's defaults.</summary>
    internal static Dictionary<string, object>? Options(AgentInvocation invocation)
    {
        var options = new Dictionary<string, object>();
        if (invocation.Temperature is { } temperature && temperature is >= 0 and <= 2) options["temperature"] = temperature;
        if (invocation.ContextWindow is { } context && context is >= 512 and <= 1_048_576) options["num_ctx"] = context;
        return options.Count > 0 ? options : null;
    }

    private static async Task<string[]?> ImagesForAsync(string model, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        var images = invocation.Attachments.SelectMany(Trex.Core.Attachments.AttachmentService.ReadableFiles)
            .Where(path => Trex.Core.Attachments.AttachmentService.Classify(path) == Trex.Core.Attachments.AttachmentKind.Image).Take(8).ToList();
        if (images.Count == 0) return null;
        try
        {
            if (await ShowAsync(model, cancellationToken).ConfigureAwait(false) is not { } show || ApplyShow(new ModelInfo { Id = model }, show).Vision != true) return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { return null; }
        return images.Where(path => new FileInfo(path).Length < 20 * 1024 * 1024).Select(path => Convert.ToBase64String(File.ReadAllBytes(path))).ToArray();
    }

    [GeneratedRegex(@"<think>[\s\S]*?(</think>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();

    /// <summary>Removes &lt;think&gt; sections some local models emit; that is internal reasoning, not an answer.</summary>
    public static string StripThinking(string text) => ThinkBlock().Replace(text, "");

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..197] + "...";
}
