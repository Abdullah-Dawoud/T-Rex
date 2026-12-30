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
/// OpenCode's own configuration does not deny. A switch the user turned off is
/// passed as OpenCode's own permission rules, merged after the user's config
/// (see <see cref="PermissionEnvironment"/>).
/// </summary>
public sealed class OpenCodeAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    private int _usageTimeouts;
    private long _usagePausedUntil;
    public override AdapterStability Stability => AdapterStability.Stable;
    public override string Id => "opencode";
    public override bool TakesToolServers => true;
    public override string Name => "OpenCode";
    public override string Provider => "OpenCode (many providers)";

    public override SubagentSupport Subagents { get; } = new(Native: true, CanDisable: false, CanLimit: false, CanChooseModel: false,
        "OpenCode has its own sub-agents (configured in OpenCode's own agent settings). T-Rex does not control or count them.");
    public override string Description => "Open-source coding agent for many model providers, including free and local models.";
    public override ImageTransportKind ImageTransport => ImageTransportKind.FileArgument;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.WebResearch, Capability.CodeReview,
        Capability.Testing, Capability.Planning, Capability.Debugging, Capability.Documents, Capability.Images, Capability.Skills,
    };
    protected override string[] CommandNames => ["opencode"];
    /// <summary>OpenCode 2 and later. The older package stops at OpenCode 1, which knows fewer models and has no server T-Rex can ask.</summary>
    internal const string CurrentPackage = "@opencode/cli";
    internal const string FirstPackage = "opencode-ai";
    protected override string? NpmPackage => CurrentPackage;

    public override AgentDetection Detect(IPlatformService platform)
    {
        var detection = base.Detect(platform);
        return detection is { Path: { } path, Version.Length: 0 } ? detection with { Version = ToolLocator.ReadVersion(path, FirstPackage) } : detection;
    }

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
        NpmPackage = CurrentPackage,
        UpdateArguments = ["upgrade"],
        OfficialUrl = "https://opencode.ai/docs/",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "npm install -g @opencode/cli",
            [OsKind.MacOS] = "curl -fsSL https://opencode.ai/v2/install | bash   (or: brew install anomalyco/tap/opencode-v2)",
            [OsKind.Linux] = "curl -fsSL https://opencode.ai/v2/install | bash",
        },
        WhatGetsInstalled = "OpenCode (npm package @opencode/cli) in your npm global folder.",
        SizeHint = "about 280 MB",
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
        if (v2 && await ServedCatalogAsync(detection, projectPath, cancellationToken).ConfigureAwait(false) is { Count: > 0 } served)
            return ModelDiscovery.From(served, "opencode serve /api/model", "");
        // The native listing is authoritative: it includes plugin and configured-endpoint models that the API catalog can omit
        // (live OpenCode 2.0.10: `api model.list` returned no rows while `models` listed 490). The API only enriches it,
        // or stands in when the listing stays empty after the cold-start recheck.
        var args = DiscoveryArguments(v2, refresh);
        var source = "opencode " + string.Join(' ', args);
        var result = await RunQuietAsync(detection, args, "model list", cancellationToken, 24, projectPath).ConfigureAwait(false);
        if (!result.Succeeded && !v2 && args.Length > 1)
        {
            // An OpenCode 1 that cannot reach the catalog (or is too old for --refresh) still has the list it saved.
            args = DiscoveryArguments(v2, false);
            source = "opencode " + string.Join(' ', args);
            result = await RunQuietAsync(detection, args, "saved model list", cancellationToken, 15, projectPath).ConfigureAwait(false);
        }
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
                        models = WithDetails(models, catalog);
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

    private static readonly HttpClient CatalogHttp = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
    /// <summary>How long the list must stay the same before it counts as read.</summary>
    internal static readonly TimeSpan CatalogSettle = TimeSpan.FromMilliseconds(1200);
    /// <summary>
    /// How long OpenCode gets, from its first answer, to download the current catalog. OpenCode gives its own download 10 seconds, starts it
    /// after it already answers, and says nothing when the downloaded catalog is the one it had.
    /// </summary>
    internal static readonly TimeSpan CatalogDownload = TimeSpan.FromSeconds(13);

    /// <summary>
    /// OpenCode 2 answers 'models' from a background service that reads its providers after it starts: the first answers are empty, then
    /// OpenCode's own few models, then all of them (live 2.0.10: 0, 10, 500 within 2.4 seconds). T-Rex ends whatever a finished command left
    /// running, so each 'opencode models' found a service that had only just started and the list stayed empty. One private server is kept
    /// for as long as the reading takes instead, on this computer only and behind a password made for it, and is then stopped.
    /// The first complete list is only the one OpenCode saved earlier, or the one built into that version: the current one is downloaded
    /// behind it. Stopping there gave a computer with an older OpenCode, or a slow one, the same old models on every refresh, and the
    /// download that would have replaced them never got to be saved. So the server stays until OpenCode says it has the new catalog
    /// (its models-dev.refreshed event), the list itself changes, or the time a download can take has passed.
    /// Null when this OpenCode cannot serve; the caller then uses the command.
    /// </summary>
    private async Task<IReadOnlyList<ModelInfo>?> ServedCatalogAsync(AgentDetection detection, string? projectPath, CancellationToken cancellationToken)
    {
        var port = FreePort();
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        var environment = new Dictionary<string, string?>(AgentEnvironment(), StringComparer.OrdinalIgnoreCase) { ["OPENCODE_SERVER_PASSWORD"] = password };
        var authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("opencode:" + password)));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var server = Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path!, WorkingDirectory = projectPath ?? Platform.Paths.DataRoot.EnsureDirectory(),
            Arguments = ["serve", "--hostname", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            Timeout = TimeSpan.FromSeconds(45), Label = "OpenCode model server", Environment = environment,
        }, stop.Token);
        IReadOnlyList<ModelInfo>? models = null;
        Task<bool>? downloaded = null;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan changed = default, firstRows = default;
            var content = "";
            var settledOnce = false;
            var heard = false;
            while (!server.IsCompleted && clock.Elapsed < (firstRows == default ? TimeSpan.FromSeconds(20) : firstRows + CatalogDownload + CatalogSettle))
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/model");
                    request.Headers.Authorization = authorization;
                    using var response = await CatalogHttp.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                    if (response.IsSuccessStatusCode)
                    {
                        downloaded ??= CatalogDownloadedAsync(port, authorization, stop.Token);
                        var rows = ParseServedCatalog(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                        var seen = string.Join('\n', rows.Select(row => row.Id + "\t" + row.DisplayName + "\t" + row.ContextWindow));
                        // The new catalog changes the list a moment after it is announced, so the quiet time starts again there.
                        var announced = !heard && downloaded is { IsCompletedSuccessfully: true, Result: true };
                        if (seen != content || announced)
                        {
                            // A list that had settled and then changed is the downloaded one, also when the announcement was missed.
                            heard |= announced || settledOnce;
                            changed = clock.Elapsed;
                        }
                        content = seen;
                        models = rows;
                        if (rows.Count > 0)
                        {
                            if (firstRows == default) firstRows = clock.Elapsed;
                            if (clock.Elapsed - changed >= CatalogSettle)
                            {
                                if (heard) return rows;
                                settledOnce = true;
                            }
                        }
                    }
                }
                catch (HttpRequestException) { /* still starting */ }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { /* busy reading its providers */ }
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
            return models;
        }
        catch (JsonException) { return null; }
        finally
        {
            stop.Cancel();
            try { await server.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>True once OpenCode's event stream says a new catalog was downloaded and saved; false when the stream ends or is not offered.</summary>
    private static async Task<bool> CatalogDownloadedAsync(int port, System.Net.Http.Headers.AuthenticationHeaderValue authorization, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/event");
            request.Headers.Authorization = authorization;
            using var response = await CatalogHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                if (line.Contains("\"models-dev.refreshed\"", StringComparison.Ordinal)) return true;
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { return false; }
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The server's catalog in the order, and with the free and local marks, of the command's list.</summary>
    internal static IReadOnlyList<ModelInfo> ParseServedCatalog(string json)
    {
        var details = ParseCatalog(json);
        return WithDetails(ParseModels(string.Join('\n', details.Select(model => model.Id))), details);
    }

    private static IReadOnlyList<ModelInfo> WithDetails(IReadOnlyList<ModelInfo> listed, IReadOnlyList<ModelInfo> details)
    {
        var byId = details.ToDictionary(model => model.Id, StringComparer.Ordinal);
        return listed.Select(model => byId.TryGetValue(model.Id, out var detail)
            ? detail with { CostHint = model.CostHint, Provider = model.Provider } : model).ToArray();
    }

    internal static string CatalogCompatibilityDiagnostic(string nativeLog) => nativeLog.Split('\n').Any(line =>
        line.Contains("configuration normalization diagnostic", StringComparison.Ordinal)
        && line.Contains("path=$.provider.", StringComparison.Ordinal)
        && line.Contains("omitted unsupported legacy setting", StringComparison.Ordinal))
        ? "OpenCode exposed no model routes and reported unsupported legacy provider settings. Review the provider configuration for OpenCode 2, check that its endpoint is running and its required credentials are available, then refresh models."
        : "";

    // V2's models command waits for provider loading and has no --refresh flag.
    internal static string[] DiscoveryArguments(bool v2, bool refresh) => v2 ? ["models"] : refresh ? ["models", "--refresh"] : ["models"];

    internal static int? MajorVersion(string version) =>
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
    /// <summary>
    /// Whether the project (or a folder above it, up to its repository's root) has OpenCode settings of its own. Only then can its models
    /// differ from the person's own list. Every other project shares that one list, so it can never be left with an old copy.
    /// </summary>
    public static bool HasOwnConfig(string project)
    {
        try
        {
            for (var folder = new DirectoryInfo(project); folder is not null; folder = folder.Parent)
            {
                // The home folder's own .opencode is the person's settings, not a project's.
                if (string.Equals(folder.FullName, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase)) return false;
                if (File.Exists(Path.Combine(folder.FullName, "opencode.json")) || File.Exists(Path.Combine(folder.FullName, "opencode.jsonc"))
                    || Directory.Exists(Path.Combine(folder.FullName, ".opencode"))) return true;
                if (Path.Exists(Path.Combine(folder.FullName, ".git"))) return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }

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
    public static string EndpointProblem(string model, IEnumerable<string> configFiles, Func<Uri, bool> reachable) =>
        Endpoint(model, configFiles) is not { } endpoint || reachable(endpoint.Uri) ? "" : Unreachable(model, endpoint.Provider, endpoint.Uri);

    /// <summary>
    /// The same check without holding a thread: the connection attempt is awaited (at most 1.2 seconds), so it is safe to call from the UI
    /// thread or a thread pool thread.
    /// </summary>
    public static async Task<string> EndpointProblemAsync(string model, IEnumerable<string> configFiles, CancellationToken cancellationToken,
        Func<Uri, CancellationToken, Task<bool>>? reachable = null)
    {
        if (Endpoint(model, configFiles) is not { } endpoint) return "";
        return await (reachable ?? ReachableAsync)(endpoint.Uri, cancellationToken).ConfigureAwait(false) ? "" : Unreachable(model, endpoint.Provider, endpoint.Uri);
    }

    private static string Unreachable(string model, string provider, Uri uri) =>
        $"The endpoint for provider \"{provider}\" ({uri.Scheme}://{uri.Authority}) is not reachable, so {model} cannot answer. Start that service or choose another model.";

    /// <summary>The custom endpoint the first configuration file that sets one gives the model's provider, or null.</summary>
    private static (Uri Uri, string Provider)? Endpoint(string model, IEnumerable<string> configFiles)
    {
        var slash = model.IndexOf('/');
        if (slash <= 0) return null;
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
                return (uri, provider);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }

    internal static async Task<bool> ReachableAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, limit.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException or ArgumentException) { return false; }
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
    /// Usage from 'session export', which the adapter reads through a capped pipe: a long session can come back cut at that cap. The
    /// numbers in a cut read are real but they are not the whole bill, so the report is marked partial and its source says why, instead
    /// of passing a smaller number off as the complete one.
    /// </summary>
    internal static UsageReport? UsageFromExport(ProcessResult export)
    {
        if (!export.Succeeded || ParseSessionExportUsage(export.Stdout) is not { } usage) return null;
        return export.OutputTruncated
            ? usage with { IsPartialAggregate = true, Source = usage.Source + " - export was cut at the output limit" }
            : usage;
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

    internal static List<string> BuildArguments(AgentInvocation invocation, bool v2 = false)
    {
        var args = new List<string> { "run", "--format", "json" };
        // OpenCode 2 hands a run to a background service that is already running, and that service keeps the environment it was started with:
        // the control entry (OPENCODE_CONFIG) T-Rex sets for this run is silently ignored (a stale pipe from an earlier T-Rex, or another
        // project's file), so the agent had no T-Rex browser and said it was "not connected". A private server per run reads this run's own
        // environment. A private server hides providers the user configured themselves (checked live on 2.0.10), so it is used only for
        // OpenCode's own built-in route, which it serves; any other route keeps the shared service.
        if (v2 && ConfigFrom(invocation.McpServers) is not null && invocation.Model?.StartsWith("opencode/", StringComparison.Ordinal) == true) args.Add("--standalone");
        if (ModelName.IsValidRoute(invocation.Model))
        {
            var model = invocation.Model!;
            if (v2 && ModelName.IsSafeKey(invocation.Effort)) model += "#" + invocation.Effort;
            else if (ModelName.IsSafeKey(invocation.Effort)) args.AddRange(["--variant", invocation.Effort!]);
            args.AddRange(["--model", model]);
        }
        // Read-only turns use OpenCode's built-in read-only "plan" agent: a call that may not write gets it at every level, and a switch the user
        // turned off is enforced separately by the edit deny rule in PermissionEnvironment, so a call that may still write keeps its own agent.
        // A call that carries T-Rex's tools (the panel's browser, the terminal) is not planning: OpenCode's plan agent answers every prompt for those
        // tools with "rejected" in a run nobody can answer, so the task died on its first tool. Such a call keeps the default agent and gets the
        // same protection as a deny rule on the edit tools instead (PermissionEnvironment).
        if (!invocation.AllowWrites && !CarriesTools(invocation)) args.AddRange(["--agent", "plan"]);
        else if (invocation.AllowCommands) args.Add("--auto");
        foreach (var file in invocation.Attachments.SelectMany(Trex.Core.Attachments.AttachmentService.ReadableFiles)) args.AddRange(["--file", file]);
        return args;
    }

    /// <summary>
    /// OpenCode's own permission variable (packages/opencode/src/config/config.ts: the parsed value is deep-merged into the resolved
    /// permission block). It is applied after the global, custom, project and managed configs, so a project's opencode.json cannot re-allow
    /// what T-Rex refuses here.
    /// </summary>
    internal const string PermissionVariable = "OPENCODE_PERMISSION";

    /// <summary>The configuration file an agent is pointed at, when one of its servers lives in a file T-Rex wrote for it.</summary>
    internal static string? ConfigFrom(IEnumerable<McpServerSpec> servers) =>
        servers.Select(server => server.ConfigFile).FirstOrDefault(path => path.Length > 0);

    /// <summary>
    /// The permission rules for a run that may not use the shell, or null when it may. OpenCode takes no command-line allow list, so a closed
    /// shell is a deny rule of its own shell tool: every command is refused, and only the exact commands the user approved for this request are
    /// allowed back (OpenCode applies the last matching rule, so the deny catch-all comes first). Project writes switched off denies the edit
    /// tools the same way. The shell tool is "bash" before OpenCode 2.0 and "shell" after it; both keys are set and an unknown one is ignored.
    /// </summary>
    private static bool CarriesTools(AgentInvocation invocation) => ConfigFrom(invocation.McpServers) is not null;

    internal static string? PermissionEnvironment(AgentInvocation invocation)
    {
        var rules = new Dictionary<string, object>(StringComparer.Ordinal);
        if (invocation.CommandsSwitchedOff || !invocation.AllowCommands)
        {
            var shell = new Dictionary<string, string>(StringComparer.Ordinal) { ["*"] = "deny" };
            foreach (var command in invocation.ApprovedCommands.Where(Orchestration.CommandPolicy.IsApprovable).Distinct(StringComparer.Ordinal))
                shell[command] = "allow";
            rules["bash"] = new Dictionary<string, string>(shell, StringComparer.Ordinal);
            rules["shell"] = new Dictionary<string, string>(shell, StringComparer.Ordinal);
        }
        if (invocation.WritesSwitchedOff || !invocation.AllowWrites && CarriesTools(invocation)) rules["edit"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["*"] = "deny" };
        // The folders this run works in are allowed without a prompt. A run cannot be asked: OpenCode's non-interactive runner answers
        // every permission prompt itself with "reject" (run.ts, permission.asked), which stopped a read-only dispatch in a project the
        // person had opened and trusted. Only these folders are allowed; every other path keeps OpenCode's own default, so the person's
        // own deny rules and its .env prompt stay as they are.
        if (ExternalDirectories(invocation) is { Count: > 0 } folders)
            rules["external_directory"] = folders.ToDictionary(folder => folder, _ => "allow", StringComparer.Ordinal);
        return rules.Count == 0 ? null : JsonSerializer.Serialize(rules);
    }

    /// <summary>
    /// The folders one run works in, as OpenCode external_directory patterns: the folder it starts in and the project folder of the
    /// request. OpenCode asks for any path outside the folder it considers its project root, and that root comes from the PWD it inherits.
    /// </summary>
    internal static List<string> ExternalDirectories(AgentInvocation invocation)
    {
        var patterns = new List<string>();
        foreach (var folder in new[] { invocation.WorkingDirectory, invocation.ProjectFolder })
        {
            if (folder.Length == 0) continue;
            string full;
            try { full = Path.GetFullPath(folder); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            var pattern = Path.Combine(full, "*").Replace('\\', '/');
            if (!patterns.Contains(pattern, StringComparer.Ordinal)) patterns.Add(pattern);
        }
        return patterns;
    }

    /// <summary>What OpenCode's non-interactive runner writes when it answers a permission prompt itself.</summary>
    internal static bool IsPermissionRefusal(string? text) => text is { Length: > 0 } &&
        (text.Contains("auto-rejecting", StringComparison.OrdinalIgnoreCase)
            || text.Contains("rejected permission to use this specific tool call", StringComparison.OrdinalIgnoreCase));

    /// <summary>A permission OpenCode refused for the person, in words they can act on: no provider sentence, no rule name.</summary>
    internal const string PermissionRefusedReason =
        "The agent needed permission to open a folder it was not started in, and a run cannot ask you, so it stopped.";

    /// <summary>
    /// The same sentence with the folder named, because a person cannot allow a folder they were never told about. Falls back to the
    /// sentence above when the run has no folder to name.
    /// </summary>
    internal static string PermissionRefusedReasonFor(string folder) => folder.Length == 0
        ? PermissionRefusedReason
        : "The agent needed permission to open " + folder + ", and a run cannot ask you, so it stopped. Allow that folder and run again to continue.";

    // Error-state diagnostics can prove an explicit denial. Ordinary command output cannot prove it never ran.
    internal static bool RefusedByPermission(JsonElement? state)
        => state is { } observed && Str(observed, "status") == "error" && IsPermissionRefusal(Str(observed, "error"));

    private static string RefusedToolReason(string? tool, string? target)
    {
        var action = tool is { Length: > 0 } ? $"the {PublicDiagnostic(tool, 80)} tool" : "a tool";
        var where = target is { Length: > 0 } ? $" ({PublicDiagnostic(target, 300)})" : "; the target was not reported";
        return $"OpenCode refused {action} before it ran{where}. Check the action's permissions in OpenCode or choose an agent that can complete it.";
    }

    private static string PublicDiagnostic(string value, int limit)
    {
        var safe = Redactor.Redact(value);
        return safe[..Math.Min(safe.Length, limit)];
    }

    private sealed record ToolRecord(string Name, string Target, bool ReadOnly, bool Finished, bool Refused, bool Failed)
    {
        public bool PossibleEffect => !ReadOnly && !Refused;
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
        var tools = new Dictionary<string, ToolRecord>(StringComparer.Ordinal);
        // Without native identity we cannot reconcile a later event with an earlier invocation. Avoid equating unrelated calls.
        var unidentifiedTools = 0;
        UsageReport? usage = null;
        string? sessionId = null;
        var environment = Platform.ChildEnvironment();
        // OpenCode decides what counts as an external folder from the directory it is started in, and it asks about every path outside
        // it. Started in T-Rex's own folder, the person's project is a stranger: it asked, a run cannot answer a question, and the call
        // was auto-rejected, so the first thing anyone tried failed. The run starts in the folder it is about; the allow list below
        // stays as the belt-and-braces for anything outside it.
        var startFolder = invocation.WorkingDirectory.Length > 0 ? invocation.WorkingDirectory
            : invocation.ProjectFolder.Length > 0 ? invocation.ProjectFolder : "";
        // OpenCode resolves its project root from PWD when that variable is set (run.ts: Filesystem.resolve(process.env.PWD ?? process.cwd())),
        // and PWD here is the folder T-Rex itself was started from, not the folder this run starts in. A wrong root makes every path in the
        // project an external folder, which is exactly what it then asks about.
        if (!OperatingSystem.IsWindows() && startFolder.Length > 0) environment["PWD"] = startFolder;
        if (PermissionEnvironment(invocation) is { } permission) environment[PermissionVariable] = permission;

        // The control entry lives in T-Rex's own folder, so OpenCode is pointed at it instead of reading it from the project.
        if (ConfigFrom(invocation.McpServers) is { } configFile) environment[Connections.ControlBridgeConfig.OpenCodeConfigVariable] = configFile;
        // The provider session is only proven by its first structured protocol event. Recording that once is what tells a caller the
        // run reached the provider, instead of guessing from a process id that also exists for a CLI that never answered.
        var providerSessionStarted = false;
        var run = await Runner.RunAsync(new ProcessRequest
        {
            // Exempt from the allowlist on purpose: the agent CLI needs the user's own sign-in and provider variables (see ClaudeCodeAdapter).
            Environment = environment,
            FileName = detection.Path,
            KeepOpenedWindows = invocation.AllowWrites,
            Arguments = BuildArguments(invocation, version >= 2),
            WorkingDirectory = startFolder.Length > 0 ? startFolder : invocation.WorkingDirectory,
            StdinText = WithSkills(invocation.Prompt, invocation.Skills),
            Timeout = invocation.Timeout,
            Label = $"OpenCode {invocation.Label}",
            OnStarted = handle => invocation.OnProcessStarted?.Invoke(handle.Pid),
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } evt) return;
                if (!providerSessionStarted)
                {
                    providerSessionStarted = true;
                    invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "OpenCode started the provider session")
                    {
                        NativeType = "provider_initialization", Detail = "The provider sent its first structured event for this run.",
                    });
                }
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
                        var nativeId = Str(p, "callID") ?? Str(p, "id") ?? "";
                        if (nativeId.Length == 0) nativeId = "unidentified:" + (++unidentifiedTools).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        tools.TryGetValue(nativeId, out var prior);
                        if (toolName.Length == 0) toolName = prior?.Name ?? "";
                        if (target.Length == 0) target = prior?.Target ?? "";
                        var terminal = toolName is "shell" or "bash";
                        var read = toolName is "read" or "list" or "glob" or "grep";
                        var status = state is { } toolState ? Str(toolState, "status") : null;
                        if (prior is { Finished: true }) break;
                        var finished = status is "completed" or "error";
                        var refused = RefusedByPermission(state);
                        var exit = state is { } observed && Obj(observed, "metadata") is { } metadata ? Num(metadata, "exit") : null;
                        var failed = refused || status == "error" || terminal && exit is not null and not 0;
                        tools[nativeId] = new(toolName, target, read, finished, refused, failed);
                        var url = Uri.TryCreate(input is { } urlInput ? Str(urlInput, "url") : null, UriKind.Absolute, out var parsed) ? parsed : null;
                        if (prior is null && (terminal || !read && !refused))
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, $"{toolName}{(target.Length > 0 ? ": " + PublicDiagnostic(target, 120) : "")}")
                            {
                                Surface = terminal ? AgentSurface.Terminal : url is not null ? AgentSurface.Browser : AgentSurface.Activity,
                                EventKind = terminal ? Trex.Core.Sessions.RuntimeEventKind.CommandStarted : null,
                                Id = nativeId, NativeType = toolName, Url = url, WorkingDirectory = invocation.WorkingDirectory,
                                Command = terminal ? target : "",
                            });
                        if (!finished || state is not { } end) break;
                        // Native tool output is payload, never evidence of provider authentication or transport state.
                        var combined = Str(end, "output");
                        var toolError = Str(end, "error");
                        var evidence = string.Join("\n", new[] { combined is null ? null : "Combined output:\n" + combined,
                            toolError is null ? null : "Tool error:\n" + toolError }.OfType<string>());
                        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished,
                            terminal ? (failed ? "OpenCode command failed" : "OpenCode command completed") : refused ? $"OpenCode refused {toolName}" : $"OpenCode {toolName}")
                        {
                            EventKind = terminal ? Trex.Core.Sessions.RuntimeEventKind.CommandCompleted : read && !failed
                                ? Trex.Core.Sessions.RuntimeEventKind.FileRead : Trex.Core.Sessions.RuntimeEventKind.ToolCompleted,
                            Surface = terminal ? AgentSurface.Terminal : AgentSurface.Activity,
                            Id = nativeId, NativeType = toolName, Command = terminal ? target : "", WorkingDirectory = invocation.WorkingDirectory,
                            Path = terminal ? "" : target, State = failed ? "Failed" : "Completed", ExecutionPrevented = refused,
                            ExitCode = exit is >= int.MinValue and <= int.MaxValue ? (int?)exit : null,
                            Detail = terminal ? evidence : refused ? RefusedToolReason(toolName, target) : "",
                            Stdout = terminal ? Str(end, "stdout") : null, Stderr = terminal ? Str(end, "stderr") : null,
                        });
                        break;
                    case "step_finish" when part is { } p && Obj(p, "tokens") is { } tokens:
                        var cache = Obj(tokens, "cache");
                        usage = UsageReport.Combine(usage, new UsageReport
                        {
                            InputTokens = Num(tokens, "input"), OutputTokens = Num(tokens, "output"),
                            CachedInputTokens = cache is { } c ? Num(c, "read") : null, ReasoningTokens = Num(tokens, "reasoning"),
                            CostUsd = p.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.GetDecimal() >= 0 ? cost.GetDecimal() : null, Source = "OpenCode", RawMetadata = ProviderUsage.NumericMetadata(tokens),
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
                        break;
                }
            },
        }, cancellationToken).ConfigureAwait(false);

        // OpenCode 2.x prints no step_finish tokens in its JSON stream. It records them per session, so read them back from there.
        // The reply is already complete, so this read is capped at 5 s. Measured on this computer it timed out at 20.3 s after a finished reply,
        // which made every answer arrive 20 s late for the sake of a token count.
        // When it has timed out twice in a row the count is skipped for half an hour: it cost five seconds on every reply and gave nothing.
        if (usage is null && sessionId is { Length: > 0 } && run.Pid > 0 && Environment.TickCount64 >= Interlocked.Read(ref _usagePausedUntil))
        {
            // The request's own token, so a request the person stopped does not wait up to five more seconds for a token count nobody asked for.
            var export = await RunQuietAsync(detection, ["session", "export", sessionId], "session usage", cancellationToken, 5, invocation.WorkingDirectory).ConfigureAwait(false);
            if (export.Outcome != ProcessOutcome.TimedOut) Interlocked.Exchange(ref _usageTimeouts, 0);
            else if (Interlocked.Increment(ref _usageTimeouts) >= 2)
            { Interlocked.Exchange(ref _usageTimeouts, 0); Interlocked.Exchange(ref _usagePausedUntil, Environment.TickCount64 + 30 * 60_000); }
            usage = UsageFromExport(export);
        }
        var answer = text.ToString().Trim();
        var mutatingCalls = tools.Values.Where(item => !item.ReadOnly).ToArray();
        var sideEffects = mutatingCalls.Any(item => item.PossibleEffect) || run.StreamsIncomplete;
        // A sole failed operational action cannot be counted as success from the model's prose. A tool-free answer or
        // an answer with only optional read failures is still text; task contracts separately verify required deliverables.
        var noCompletedAction = mutatingCalls.Length > 0 && mutatingCalls.All(item => item.Failed);
        var refusal = tools.Values.LastOrDefault(item => item.Refused);
        var anySuccessfulAction = tools.Values.Any(item => item.Finished && !item.Failed);
        var permissionRefused = IsPermissionRefusal(run.Stderr) || IsPermissionRefusal(error)
            || refusal is not null && !anySuccessfulAction && (answer.Length == 0 || noCompletedAction);
        if (error is null && answer.Length > 0 && run.Outcome == ProcessOutcome.Ok && !noCompletedAction && !permissionRefused)
        {
            RecordVerified(detection.Version);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = answer, Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                ProcessOutcome = run.Outcome, HostTermination = run.HostTermination, StreamsIncomplete = run.StreamsIncomplete, SideEffectsPossible = sideEffects };
        }
        // Stdout is the provider protocol (including assistant prose and tool payloads), not a diagnostic stream.
        // Keep stderr for classification; retain only bounded, sanitized diagnostic lines, never the raw protocol.
        var diagnostics = new[] { error, run.Stderr }.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => PublicDiagnostic(value!, 4000));
        var detail = error ?? DiagnosticLine(run.Stderr);
        var failure = FailureFrom(run with { Stdout = "" }, detail);
        var signal = run.Outcome is ProcessOutcome.Ok or ProcessOutcome.ExitNonZero ? StructuredFailure(errorType, errorStatus) : null;
        var providerTerminated = run.Outcome is ProcessOutcome.Cancelled or ProcessOutcome.TimedOut or ProcessOutcome.StartFailed;
        var unverifiedClaim = run.Outcome == ProcessOutcome.Ok && noCompletedAction && answer.Length > 0;
        if (providerTerminated) permissionRefused = false;
        return failure with { Usage = usage,
            Outcome = !providerTerminated && permissionRefused ? RunOutcome.Failed
                : !providerTerminated && signal?.State == AgentAvailabilityState.AuthenticationRequired ? RunOutcome.AuthRequired
                : !providerTerminated && noCompletedAction ? RunOutcome.Failed : failure.Outcome,
            Failure = permissionRefused ? new ProviderFailure(AgentAvailabilityState.PermissionBlocked, "provider_permission_unanswered") : signal ?? failure.Failure,
            Reason = permissionRefused ? RefusedToolReason(refusal?.Name, refusal?.Target)
                : errorType == "provider.no-route" && signal is not null
                ? failure.Reason + " Refresh models in T-Rex and select a route supported by your OpenCode catalog."
                : noCompletedAction && error is null && !providerTerminated ? "OpenCode reported that the requested action failed. T-Rex did not count its answer as proof of completion."
                : failure.Reason,
            Diagnostics = string.Join("\n", diagnostics), SuppressUnverifiedPartial = unverifiedClaim,
            SideEffectsPossible = sideEffects,
            FallbackEligible = failure.FallbackEligible && signal?.State is not (AgentAvailabilityState.AdapterConfigurationError or AgentAvailabilityState.Disconnected)
                && !permissionRefused && !sideEffects,
            FailureStage = run.Outcome == ProcessOutcome.StartFailed || run.Pid == 0 ? "Process launch"
                : permissionRefused && refusal is not null || noCompletedAction ? "Provider tool"
                : error is not null ? "Provider session" : "Process exit" };
    }

    private static string? DiagnosticLine(string stderr) => stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault(line => LooksLikeAuthProblem(line) || ProviderConnectionStatus.FromTransportError(line) is not null)
        ?? FirstMeaningfulLine(stderr);
}
