using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Agents;

/// <summary>
/// OpenAI Codex CLI through <c>codex exec</c> (documented non-interactive
/// mode). The prompt goes through stdin; events are read from <c>--json</c>.
/// </summary>
public sealed partial class CodexAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    public override string Id => "codex";
    public override string Name => "Codex";
    public override bool CanEnforceReadOnly => true;
    public override bool TakesToolServers => true;
    public override ImageTransportKind ImageTransport => ImageTransportKind.NativeImageFlag;
    public override string Provider => "OpenAI";

    public override SubagentSupport Subagents { get; } = new(Native: true, CanDisable: true, CanLimit: true, CanChooseModel: false,
        "Codex has its own multi-agent feature, on by default. T-Rex can turn it off for a run or set Codex's own limit on concurrent sub-agents (agents.max_threads). Codex still decides when to use them.");
    public override string Description => "Coding, code review and planning.";
    public override AdapterStability Stability => AdapterStability.Stable;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.CodeReview, Capability.Testing,
        Capability.Planning, Capability.Debugging, Capability.Mcp, Capability.Skills, Capability.Images,
    };
    // Parallel Codex runs in one project have caused state conflicts; keep one at a time.
    public override int MaxConcurrentRuns => 1;
    public override ModelSettingsSupport ModelSettings { get; } = new()
    {
        ReasoningEfforts = Efforts, SupportsTools = true, SupportsVision = true, SupportsCustomEndpoint = true,
        Source = "codex exec: --model, -c model_reasoning_effort, -i (images), model_providers.",
    };
    public override string DataDestination(string? model) => "OpenAI cloud (Codex)";
    protected override string[] CommandNames => ["codex"];
    protected override string? NpmPackage => "@openai/codex";

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Npm,
        NpmPackage = "@openai/codex",
        UpdateArguments = ["update"],
        OfficialUrl = "https://github.com/openai/codex#installing-and-running-codex-cli",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "npm install -g @openai/codex",
            [OsKind.MacOS] = "npm install -g @openai/codex   (or: brew install --cask codex)",
            [OsKind.Linux] = "npm install -g @openai/codex",
        },
        WhatGetsInstalled = "The Codex CLI (npm package @openai/codex) in your npm global folder.",
        SizeHint = "about 100 MB",
        AdminNote = "Usually no administrator rights. On macOS/Linux, npm needs them only if Node.js was installed system-wide.",
        AccountNote = "Needs a ChatGPT plan or an OpenAI API key. Your requests and the files Codex reads go to OpenAI.",
        LoginArguments = ["login"],
        LoginInstructions = "A terminal opens and runs 'codex login'. Your browser opens the OpenAI sign-in page; Codex stores the sign-in itself. T-Rex never sees your password.",
        LoginDocsUrl = "https://github.com/openai/codex#using-codex-with-your-chatgpt-plan",
    };

    public override async Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AuthCheck.Unknown;
        // 'codex login status' reads Codex's own stored sign-in; it uses no model quota.
        var result = await RunQuietAsync(detection, ["login", "status"], "sign-in check", cancellationToken, 20).ConfigureAwait(false);
        return InterpretLoginStatus(result);
    }

    internal static AuthCheck InterpretLoginStatus(ProcessResult result)
    {
        var text = (result.Stdout + "\n" + result.Stderr).Trim();
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(item => item.StartsWith("Logged in", StringComparison.OrdinalIgnoreCase)) ?? "";
        if (result.Succeeded && line.Length > 0) return new AuthCheck(AuthState.SignedIn, "", Redactor.Redact(line.Replace("Logged in using ", "", StringComparison.OrdinalIgnoreCase)));
        if (text.Split('\n', StringSplitOptions.TrimEntries).Any(item =>
            item.Equals("Not logged in", StringComparison.OrdinalIgnoreCase)))
            return new AuthCheck(AuthState.SignedOut, "Codex is not signed in.");
        return new AuthCheck(AuthState.Unknown, FirstMeaningfulLine(text) ?? "Codex did not report its sign-in state.");
    }

    public override async Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return ModelDiscovery.Unavailable("Codex is not installed.");
        const string protocol = "Codex app-server model/list";
        var models = new List<ModelInfo>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? error = null;
        bool complete = false;
        ProcessHandle? handle = null;
        const string initialize = """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"tirex","version":"2"}}}
            {"jsonrpc":"2.0","method":"initialized"}
            {"jsonrpc":"2.0","id":2,"method":"model/list","params":{"limit":100,"includeHidden":false}}

            """;
        var process = await Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path, Arguments = ["app-server"], WorkingDirectory = Platform.Paths.DataRoot.EnsureDirectory(),
            StdinText = initialize.Replace("\r\n", "\n"), KeepStdinOpen = true, Timeout = TimeSpan.FromSeconds(16),
            Label = "Codex model catalog", Environment = AgentEnvironment(), OnStarted = started => handle = started,
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } message || Num(message, "id") is not { } id || id < 2) return;
                if (Obj(message, "error") is { } failure) error = Str(failure, "message") ?? "Codex rejected model/list.";
                else if (Obj(message, "result") is { } result)
                {
                    try
                    {
                        models.AddRange(ParseModelPage(result));
                        var cursor = Str(result, "nextCursor");
                        if (string.IsNullOrEmpty(cursor)) complete = true;
                        else if (cursor.Length <= 2048 && cursors.Count < 19 && cursors.Add(cursor))
                        {
                            handle?.WriteStdinLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id + 1,
                                method = "model/list", @params = new { limit = 100, includeHidden = false, cursor } }));
                            return;
                        }
                        else error = "Codex returned an invalid or oversized model list.";
                    }
                    catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
                    { error = "Codex returned an unreadable model list."; }
                }
                handle?.CloseStdin();
                handle?.Kill();
            },
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (complete) return ModelDiscovery.From(models.DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray(), protocol, "Codex reported no models.");
        if (error is not null && LooksLikeAuthProblem(error))
            return ModelDiscovery.AuthenticationRequired("Sign in to Codex to see its models.", protocol);
        if (process.Outcome == ProcessOutcome.TimedOut)
            return ModelDiscovery.Offline("Codex app-server did not answer the model list request.", protocol);

        // Older CLI builds may only support the debug catalog.
        const string source = "codex debug models";
        var result = await RunQuietAsync(detection, ["debug", "models"], "model list", cancellationToken, 10).ConfigureAwait(false);
        if (!result.Succeeded) return ModelDiscovery.CliFailure(result, Name, source);
        try { return ModelDiscovery.From(ParseModels(result.Stdout), source, "Codex reported no models."); }
        catch (JsonException) { return ModelDiscovery.Failed("Codex's model list is in a format T-Rex does not understand.", source); }
    }

    internal static IReadOnlyList<ModelInfo> ParseModelPage(JsonElement result)
    {
        if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing Codex model data.");
        var models = new List<ModelInfo>();
        foreach (var row in data.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || row.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            var id = Str(row, "model") ?? Str(row, "id");
            if (!ModelName.IsValid(id)) continue;
            var efforts = row.TryGetProperty("supportedReasoningEfforts", out var levels) && levels.ValueKind == JsonValueKind.Array
                ? levels.EnumerateArray().Where(level => level.ValueKind == JsonValueKind.Object)
                    .Select(level => Str(level, "reasoningEffort")).OfType<string>().Where(Efforts.Contains).Distinct().ToArray() : [];
            models.Add(new()
            {
                Id = id!, DisplayName = ModelLabels.Complete(id!, Str(row, "displayName") ?? ""), Provider = "OpenAI", Description = Str(row, "description") ?? "",
                Efforts = efforts, DefaultEffort = Str(row, "defaultReasoningEffort"),
                Reasoning = efforts.Length > 0 ? true : null,
                Recommended = row.TryGetProperty("isDefault", out var isDefault) && isDefault.ValueKind == JsonValueKind.True,
                Vision = row.TryGetProperty("inputModalities", out var input) && input.ValueKind == JsonValueKind.Array
                    ? input.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == "image") : null,
                ContextWindow = Num(row, "contextWindow"), MaxOutputTokens = Num(row, "maxOutputTokens"),
            });
        }
        if (data.GetArrayLength() > 0 && models.Count == 0 && data.EnumerateArray().Any(row => row.ValueKind != JsonValueKind.Object
            || !row.TryGetProperty("hidden", out var hidden) || hidden.ValueKind != JsonValueKind.True))
            throw new JsonException("No recognized Codex models.");
        return models;
    }

    /// <summary>
    /// Plan and usage limits through Codex's documented app-server protocol
    /// (initialize, then account/rateLimits/read). It reads Codex's stored sign-in
    /// and uses no model quota. The process is stopped as soon as the answer arrives.
    /// </summary>
    public async Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AccountUsage.NotReported("Codex is not installed.");
        JsonElement? answer = null;
        string? error = null;
        ProcessHandle? handle = null;
        const string requests = """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"trex","version":"2"}}}
            {"jsonrpc":"2.0","method":"initialized"}
            {"jsonrpc":"2.0","id":2,"method":"account/rateLimits/read"}

            """;
        await Runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path, Arguments = ["app-server"], WorkingDirectory = Platform.Paths.DataRoot.EnsureDirectory(),
            StdinText = requests.Replace("\r\n", "\n"), KeepStdinOpen = true, Timeout = TimeSpan.FromSeconds(30), Label = "Codex usage check",
            OnStarted = started => handle = started,
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } message || !message.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || id.GetInt32() != 2) return;
                if (message.TryGetProperty("result", out var result)) answer = result.Clone();
                else error = Obj(message, "error") is { } e ? Str(e, "message") : "no result";
                handle?.CloseStdin();
                handle?.Kill();
            },
        }, cancellationToken).ConfigureAwait(false);
        if (answer is { } value) return AccountUsageParser.FromCodex(value);
        return AccountUsage.NotReported(error is null ? "Codex did not answer the usage request in time." : "Codex could not report usage: " + Redactor.Redact(error));
    }

    /// <summary>Parses the JSON of 'codex debug models'. Only models Codex itself lists (visibility "list") are returned.</summary>
    internal static IReadOnlyList<ModelInfo> ParseModels(string json)
    {
        var start = json.IndexOf('{');
        if (start < 0) throw new JsonException("No JSON object.");
        using var document = JsonDocument.Parse(json[start..]);
        if (!document.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) throw new JsonException("No models array.");
        var list = new List<(int Priority, ModelInfo Model)>();
        foreach (var model in models.EnumerateArray())
        {
            var id = Str(model, "slug");
            if (id is null || !ModelName.IsValid(id)) continue;
            if (Str(model, "visibility") is { } visibility && visibility != "list") continue;
            var efforts = model.TryGetProperty("supported_reasoning_levels", out var levels) && levels.ValueKind == JsonValueKind.Array
                ? levels.EnumerateArray().Where(level => level.ValueKind == JsonValueKind.Object)
                    .Select(level => Str(level, "effort")).OfType<string>().Where(Efforts.Contains).Distinct().ToList() : [];
            var priority = model.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : int.MaxValue;
            list.Add((priority, new ModelInfo
            {
                Id = id, DisplayName = ModelLabels.Complete(id, Str(model, "display_name") ?? ""), Provider = "OpenAI", Description = Str(model, "description") ?? "",
                ContextWindow = Num(model, "context_window"), MaxOutputTokens = Num(model, "max_output_tokens"),
                DefaultEffort = Str(model, "default_reasoning_level"), Location = PrivacyKind.Cloud, Efforts = efforts,
                Vision = model.TryGetProperty("input_modalities", out var modalities) && modalities.ValueKind == JsonValueKind.Array ? modalities.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "image") : null,
                Reasoning = efforts.Count > 0 ? true : null,
            }));
        }
        return list.OrderBy(item => item.Priority).Select(item => item.Model).ToList();
    }

    /// <summary>Environment variable that carries a provider API key to Codex.</summary>
    public const string ProviderKeyVariable = "TREX_PROVIDER_API_KEY";

    internal static readonly string[] Efforts = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
    private static readonly JsonSerializerOptions TomlStrings = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static List<string> BuildArguments(AgentInvocation invocation, string lastMessagePath, CodexOwnTools? own = null)
    {
        // Crash-recovery inspection, a user switch that turned project writes off, or a call that may not write: Codex's own read-only sandbox.
        // Least privilege applies below Full Access; Full Access narrows nothing, because the user granted everything explicitly.
        var readOnly = invocation.RecoveryReadOnly || invocation.WritesSwitchedOff
            || !invocation.AllowWrites && invocation.NativeAccess != NativeAccessLevel.Full;
        var args = new List<string>
        {
            "exec", "--ephemeral", "--skip-git-repo-check", "--json",
            "-C", invocation.WorkingDirectory,
            "--sandbox", readOnly ? "read-only" : "workspace-write",
            "-o", lastMessagePath,
        };
        // T-Rex narrows Codex only where the user switched something off. Codex's own workspace-write sandbox is the default; the user's access
        // level (Settings, or Full under T-Rex's Full Access) swaps in Codex's documented sandbox flags (NativeAccess).
        var access = readOnly ? NativeAccessLevel.Standard : invocation.NativeAccess;
        // Crash-recovery inspection must not replay a write, and Run commands off means no shell: Codex's documented shell_tool switch.
        if (invocation.RecoveryReadOnly || invocation.CommandsSwitchedOff) args.AddRange(["-c", "features.shell_tool=false"]);
        if (access != NativeAccessLevel.Standard)
        {
            var sandbox = args.IndexOf("--sandbox");
            args.RemoveRange(sandbox, 2);
            args.InsertRange(sandbox, NativeAccess.Contract("codex", access).Flags);
        }
        // Codex's multi-agent feature is on by default. Both settings are Codex's own documented config keys.
        if (!invocation.SubagentsEnabled) args.AddRange(["-c", "features.multi_agent=false"]);
        else if (invocation.MaxSubagents > 0) args.AddRange(["-c", $"agents.max_threads={invocation.MaxSubagents.ToString(System.Globalization.CultureInfo.InvariantCulture)}"]);
        // Codex's documented switch for network inside the workspace-write sandbox (servers on this computer and the internet).
        if (access == NativeAccessLevel.Standard && !readOnly && invocation.AllowNetwork) args.AddRange(["-c", "sandbox_workspace_write.network_access=true"]);
        if (ModelName.IsValid(invocation.Model)) args.AddRange(["--model", invocation.Model!]);
        if (invocation.Effort is { } effort && Efforts.Contains(effort)) args.AddRange(["-c", $"model_reasoning_effort=\"{effort}\""]);
        if (invocation.Provider is { } provider)
        {
            // Codex's documented model_providers configuration; the key travels only as an environment variable.
            args.AddRange(["-c", "model_provider=\"trexprovider\"", "-c", $"model_providers.trexprovider.name={Toml(provider.Name)}",
                "-c", $"model_providers.trexprovider.base_url={Toml(provider.BaseUrl)}", "-c", "model_providers.trexprovider.wire_api=\"responses\""]);
            if (provider.ApiKey is { Length: > 0 }) args.AddRange(["-c", $"model_providers.trexprovider.env_key={Toml(ProviderKeyVariable)}"]);
        }
        // Images (and video frames) go to Codex as image inputs; other attachments are read from T-Rex's attachment folder.
        foreach (var image in invocation.Attachments.SelectMany(Trex.Core.Attachments.AttachmentService.ReadableFiles).Where(IsImageFile)) args.AddRange(["-i", image]);
        foreach (var server in invocation.McpServers)
        {
            if (!ModelName.IsSafeKey(server.Name)) continue;
            var prefix = "mcp_servers." + server.Name;
            // 'codex exec' never prompts, so a tool call that needs approval is refused ("approval policy is never").
            // Tools are approved by T-Rex's per-server decision (McpServerSpec.ToolsPreApproved), and for every server at Full access
            // (T-Rex's Full Access or the user's Full level for Codex). Otherwise a server keeps Codex's default.
            if (server.ToolsPreApproved || access == NativeAccessLevel.Full) args.AddRange(["-c", $"{prefix}.default_tools_approval_mode=\"approve\""]);
            // Codex gives a tool call up after 60 seconds by default and may then make it again while the first is still at work. T-Rex's
            // own servers end their long calls themselves, and some wait for the person's answer.
            if (server.ToolsPreApproved) args.AddRange(["-c", $"{prefix}.tool_timeout_sec=1800"]);
            if (server.IsRemote)
            {
                args.AddRange(["-c", $"{prefix}.url={Toml(server.Url!)}"]);
                // Codex reads the token from this environment variable; the value never appears in arguments. The name is this server's own
                // (McpServerEnvironment), so two hosted servers never read each other's token.
                if (server.BearerEnvironmentVariable is { Length: > 0 } bearer)
                    args.AddRange(["-c", $"{prefix}.bearer_token_env_var={Toml(McpServerEnvironment.Scoped(server, bearer))}"]);
                // Named headers (for example X-API-Key) are read by Codex from environment variables too: name to variable, never the value.
                var named = (server.SecretHeaders ?? new Dictionary<string, string>()).Where(header => server.SecretEnvironment.ContainsKey(header.Value)).ToList();
                if (named.Count > 0)
                    args.AddRange(["-c", $"{prefix}.env_http_headers={{{string.Join(", ", named.Select(header => $"{Toml(header.Key)} = {Toml(McpServerEnvironment.Scoped(server, header.Value))}"))}}}"]);
                continue;
            }
            args.AddRange(["-c", $"{prefix}.command={Toml(server.Command)}"]);
            // Codex drops a local server that hasn't answered within its default 10 seconds, and the model then has none of its tools. T-Rex's
            // own servers (pre-approved) start T-Rex itself, which a cold start or an antivirus scan can hold up past that.
            if (server.ToolsPreApproved) args.AddRange(["-c", $"{prefix}.startup_timeout_sec=60"]);
            args.AddRange(["-c", $"{prefix}.args=[{string.Join(", ", server.Arguments.Select(Toml))}]"]);
            // Secrets are passed by environment variable name, never as a value on the command line.
            if (server.SecretEnvironment.Count > 0)
                args.AddRange(["-c", $"{prefix}.env_vars=[{string.Join(", ", server.SecretEnvironment.Keys.Select(Toml))}]"]);
        }
        // A run limited to the tools T-Rex supplied (Spino) leaves the person's own Codex servers, apps and plugins off: each one starts or
        // signs in with every run, slows it down, and puts tools of its own beside the ones the run is for.
        if (invocation.OnlySuppliedTools && own is not null)
        {
            var supplied = invocation.McpServers.Select(server => server.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var name in own.Servers.Where(name => ModelName.IsSafeKey(name) && !supplied.Contains(name)))
                args.AddRange(["-c", $"mcp_servers.{name}.enabled=false"]);
            // Only switches this Codex has: it refuses a feature it doesn't know. Codex's own browser and computer control are off too:
            // the run already has T-Rex's tools for the screen, and a second, separate browser of Codex's answered "not available".
            foreach (var feature in new[] { "apps", "plugins", "browser_use", "browser_use_external", "computer_use" }.Where(own.Features.Contains))
                args.AddRange(["-c", $"features.{feature}=false"]);
        }
        args.Add("-");
        return args;
    }

    /// <summary>The person's own Codex setup a run limited to T-Rex's tools turns off: the servers in their config.toml, and which feature switches this Codex has.</summary>
    internal sealed record CodexOwnTools(IReadOnlyList<string> Servers, IReadOnlySet<string> Features);

    /// <summary>The server names in a Codex config.toml ([mcp_servers.NAME] tables).</summary>
    internal static IReadOnlyList<string> ConfiguredServers(string? configText)
    {
        if (string.IsNullOrEmpty(configText)) return [];
        var names = new List<string>();
        foreach (System.Text.RegularExpressions.Match match in ServerTable().Matches(configText))
        {
            var name = match.Groups[1].Value.Trim('"', '\'');
            if (!names.Contains(name)) names.Add(name);
        }
        return names;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\[\s*mcp_servers\s*\.\s*(""[^""\]]+""|'[^'\]]+'|[A-Za-z0-9_-]+)\s*[\].]", System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex ServerTable();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<IReadOnlySet<string>>> FeatureLists = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Codex's feature switches ('codex features list'), read once per Codex program. Empty when it can't tell, or not read yet.</summary>
    private IReadOnlySet<string> KnownFeatures(string executable)
    {
        var list = FeatureLists.GetOrAdd(executable, path => Task.Run(async () =>
        {
            try
            {
                var run = await Runner.RunAsync(new ProcessRequest
                {
                    FileName = path, Arguments = ["features", "list"], WorkingDirectory = Path.GetTempPath(), Timeout = TimeSpan.FromSeconds(20), Environment = AgentEnvironment(),
                    Label = "Codex features",
                }, CancellationToken.None).ConfigureAwait(false);
                return (IReadOnlySet<string>)run.Stdout.Split('\n').Select(line => line.Trim().Split(' ', 2)[0]).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { return new HashSet<string>(); }
        }));
        // The first run waits for the list at most two seconds; past that it leaves the switches as they are.
        if (!list.IsCompleted) list.Wait(TimeSpan.FromSeconds(2));
        return list.IsCompletedSuccessfully ? list.Result : new HashSet<string>();
    }

    private CodexOwnTools? OwnTools(AgentInvocation invocation, string executable, IDictionary<string, string?> environment)
    {
        if (!invocation.OnlySuppliedTools) return null;
        var home = environment.TryGetValue("CODEX_HOME", out var configured) && configured is { Length: > 0 } ? configured
            : Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } inherited ? inherited
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        string? text = null;
        try { var file = Path.Combine(home, "config.toml"); if (File.Exists(file) && new FileInfo(file).Length < 1024 * 1024) text = File.ReadAllText(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new CodexOwnTools(ConfiguredServers(text), KnownFeatures(executable));
    }

    private static string Toml(string value) => JsonSerializer.Serialize(value, TomlStrings);

    private string? _rejectedAutoExecutable;

    /// <summary>
    /// What a long-running Codex (its app server) needs to serve requests like <paramref name="invocation"/>: the same configuration
    /// overrides a 'codex exec' run gets (its servers, its switches, the person's own servers and features off where the run asks), and
    /// the environment that carries the servers' secrets and Codex's own sign-in.
    /// </summary>
    internal (IReadOnlyList<string> Overrides, IDictionary<string, string?> Environment) AppServerSetup(string executable, AgentInvocation invocation)
    {
        var args = BuildArguments(invocation, "unused", OwnTools(invocation, executable, AgentEnvironment()));
        var overrides = new List<string>();
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i] == "-c") overrides.AddRange(["-c", args[++i]]);
        var environment = AgentEnvironment();
        McpServerEnvironment.Apply(environment, McpServerEnvironment.For(invocation.McpServers, localByOwnName: true));
        if (invocation.Provider?.ApiKey is { Length: > 0 } providerKey) environment[ProviderKeyVariable] = providerKey;
        return (overrides, environment);
    }

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (ModelSelection.InvocationProblem(this, invocation.Model, invocation.Effort) is { Length: > 0 } problem)
            return ModelSelection.ConfigurationError(problem);
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Codex is not installed.", FallbackEligible = true };
        var accountAuto = invocation.Provider is null && string.IsNullOrWhiteSpace(invocation.Model);
        if (accountAuto && Volatile.Read(ref _rejectedAutoExecutable) == detection.Path)
            return ModelSelection.ConfigurationError("Codex Auto was rejected by the current account. Select an available model explicitly.")
                with { FallbackEligible = false, Failure = new(AgentAvailabilityState.AdapterConfigurationError, "model_not_found") };
        var lastMessage = Path.Combine(Platform.Paths.Temp.EnsureDirectory(), $"codex-{Guid.NewGuid():N}.txt");
        var messages = new List<string>();
        UsageReport? usage = null;
        string? streamError = null;
        string? streamErrorCode = null;
        var reconnecting = 0;
        void ObserveConnection(string? diagnostic)
        {
            if (diagnostic is null || !diagnostic.TrimStart().StartsWith("Reconnecting", StringComparison.OrdinalIgnoreCase)
                && ProviderConnectionStatus.FromTransportError(diagnostic) is null) return;
            if (Interlocked.Exchange(ref reconnecting, 1) != 0) return;
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Codex connection interrupted · Waiting for the provider")
            { NativeType = "provider_reconnecting", State = "Waiting" });
        }
        // Exempt from the allowlist on purpose: Codex signs in and reaches its provider (OPENAI_*, CODEX_*, proxy and certificate settings) through the user environment. The agent is the program the user chose to run with those credentials.
        // The same environment as 'codex login' and 'codex login status' (AgentEnvironment), so CODEX_HOME is the one the user signed in to.
        var environment = AgentEnvironment();
        // Each server's secrets under its own names. Codex forwards a local server's variables by their own name (env_vars), so a name two
        // local servers use with different values is withheld and the user is told which.
        var secrets = McpServerEnvironment.For(invocation.McpServers, localByOwnName: true);
        McpServerEnvironment.Apply(environment, secrets);
        if (secrets.Withheld.Count > 0)
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, McpServerEnvironment.WithheldNotice(secrets.Withheld))
            { NativeType = "mcp_secret_withheld", State = "Warning" });
        if (invocation.Provider?.ApiKey is { Length: > 0 } providerKey) environment[ProviderKeyVariable] = providerKey;

        var shownOutput = new Dictionary<string, int>(StringComparer.Ordinal);
        // What Codex said about connected tools (a server that didn't start, a call it refused), kept for the run's diagnostics.
        var toolNotes = new List<string>();
        void ToolNote(string note) { lock (toolNotes) if (toolNotes.Count < 20) toolNotes.Add(Redactor.Redact(note.Trim())); }
        // The provider session is proven by its first structured event, not by the process existing: a CLI that never answered also
        // has a process id. Recording it once is what lets a caller tell a run that reached the provider from one that never did.
        var providerSessionStarted = 0;
        string ToolNotes() { lock (toolNotes) return string.Join("\n", toolNotes); }
        try
        {
            var run = await Runner.RunAsync(new ProcessRequest
            {
                FileName = detection.Path,
                KeepOpenedWindows = invocation.AllowWrites,
                Arguments = BuildArguments(invocation, lastMessage, OwnTools(invocation, detection.Path, environment)),
                WorkingDirectory = invocation.WorkingDirectory,
                StdinText = WithSkills(invocation.Prompt, invocation.Skills),
                Timeout = invocation.Timeout,
                Environment = environment,
                Label = $"Codex {invocation.Label}",
                OnStarted = handle => invocation.OnProcessStarted?.Invoke(handle.Pid),
                OnStderrLine = line =>
                {
                    ObserveConnection(line);
                    if (line is { Length: > 0 } && invocation.McpServers.Count > 0 && line.Contains("mcp", StringComparison.OrdinalIgnoreCase)) ToolNote(line);
                },
                OnStdoutLine = line =>
                {
                    if (TryParseJson(line) is not { } evt) return;
                    if (Interlocked.Exchange(ref providerSessionStarted, 1) == 0)
                        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Codex started the provider session")
                        { NativeType = "provider_initialization", Detail = "The provider sent its first structured event for this run." });
                    var type = Str(evt, "type") ?? "";
                    if (Obj(evt, "item") is { } item)
                    {
                        if (type == "item.completed" && Str(item, "type") == "agent_message"
                            && Interlocked.Exchange(ref reconnecting, 0) != 0)
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Codex connection restored")
                            { NativeType = "provider_connection_restored", State = "Completed" });
                        if (type == "item.completed" && Str(item, "type") == "mcp_tool_call" && Str(item, "status") is { } status && status != "completed")
                            ToolNote($"{Str(item, "server")}/{Str(item, "tool")} {status}: {(Obj(item, "error") is { } toolError ? Str(toolError, "message") : "")}");
                        HandleItem(type, item, invocation, messages, shownOutput);
                    }
                    else if (type == "turn.completed" && Obj(evt, "usage") is { } u)
                        usage = UsageReport.Combine(usage, new UsageReport { InputTokens = Num(u, "input_tokens"), OutputTokens = Num(u, "output_tokens"), CachedInputTokens = Num(u, "cached_input_tokens"), ReasoningTokens = Num(u, "reasoning_output_tokens"), Source = "Codex", RawMetadata = ProviderUsage.NumericMetadata(u) });
                    else if (type is "turn.failed" or "error")
                    {
                        if (Obj(evt, "error") is { } error)
                        {
                            streamErrorCode = Str(error, "code") ?? streamErrorCode;
                            streamError = Str(error, "message") ?? streamError;
                        }
                        streamError = Str(evt, "message") ?? streamError;
                        ObserveConnection(streamError);
                    }
                },
            }, cancellationToken).ConfigureAwait(false);

            var text = File.Exists(lastMessage) ? (await File.ReadAllTextAsync(lastMessage, cancellationToken).ConfigureAwait(false)).Trim() : "";
            if (text.Length == 0 && messages.Count > 0) text = messages[^1].Trim();
            if (run.Outcome == ProcessOutcome.Ok && text.Length > 0)
                return new AgentRunResult { Outcome = RunOutcome.Ok, Text = text, Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                    StreamsIncomplete = run.StreamsIncomplete, Diagnostics = ToolNotes() };
            var failure = FailureFrom(run, streamError);
            if (ToolNotes() is { Length: > 0 } notes) failure = failure with { Diagnostics = string.Join("\n", new[] { failure.Diagnostics, notes }.Where(part => !string.IsNullOrEmpty(part))) };
            if (IsRejectedModel(streamErrorCode, streamError))
            {
                if (accountAuto) Volatile.Write(ref _rejectedAutoExecutable, detection.Path);
                return failure with { Usage = usage, FallbackEligible = false,
                    Failure = new(AgentAvailabilityState.AdapterConfigurationError, "model_not_found") };
            }
            return failure with { Usage = usage,
                Failure = failure.Failure ?? (reconnecting != 0 && failure.Outcome is RunOutcome.Failed or RunOutcome.NoResult
                    ? new ProviderFailure(AgentAvailabilityState.Disconnected, "stream_interrupted") : null),
                FallbackEligible = failure.FallbackEligible && usage is null };
        }
        finally
        {
            try { File.Delete(lastMessage); } catch (IOException) { }
        }
    }

    internal static bool IsRejectedModel(string? code, string? error) => code == "model_not_found"
        || error is not null && System.Text.RegularExpressions.Regex.IsMatch(
            error.Replace("\\\"", "\"", StringComparison.Ordinal), """["]code["]\s*:\s*["]model_not_found["]""",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static void HandleItem(string type, JsonElement item, AgentInvocation invocation, List<string> messages, Dictionary<string, int> shownOutput)
    {
        var kind = Str(item, "type") ?? Str(item, "item_type") ?? "";
        var started = type == "item.started";
        var completed = type == "item.completed";
        var id = Str(item, "id") ?? "";
        switch (kind)
        {
            case "agent_message" when completed:
                if (Str(item, "text") is { Length: > 0 } text)
                {
                    messages.Add(text);
                    invocation.OnResponseText?.Invoke(text + "\n\n");
                }
                break;
            case "command_execution":
                if (Str(item, "command") is { } command)
                {
                    if (started) invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "Running " + Shorten(Redactor.Redact(command)))
                    { Surface = AgentSurface.Terminal, Id = id, WorkingDirectory = invocation.WorkingDirectory, NativeType = kind, Detail = Redactor.Redact(command) });
                    // Codex reports accumulated output. Emit only new text, with a bounded amount shown in the UI.
                    if (Str(item, "aggregated_output") is { Length: > 0 } output && id.Length > 0)
                    {
                        var previous = shownOutput.GetValueOrDefault(id);
                        if (output.Length > previous && previous < 100_000)
                        {
                            var delta = output[previous..];
                            shownOutput[id] = output.Length;
                            var room = Math.Min(8000, 100_000 - previous);
                            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Output, Redactor.Redact(delta.Length > room ? delta[..room] + "\n[more output omitted]" : delta))
                            { Surface = AgentSurface.Terminal, Id = id, NativeType = kind });
                        }
                    }
                    if (completed) invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, "Command finished")
                    { Surface = AgentSurface.Terminal, Id = id, NativeType = kind, ExitCode = Num(item, "exit_code") is { } code ? (int)code : null });
                }
                break;
            case "file_change" when completed:
                if (item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
                    foreach (var change in changes.EnumerateArray())
                        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, $"{Capitalize(Str(change, "kind") ?? "changed")} {Str(change, "path")}")
                        { EventKind = RuntimeEventKind.FileChanged, NativeType = kind, Id = id, Path = Redactor.Redact(Str(change, "path") ?? "") });
                break;
            case "mcp_tool_call" when started:
                var tool = Str(item, "tool") ?? "";
                var args = Obj(item, "arguments") ?? Obj(item, "input");
                var address = args is { } value ? Str(value, "url") ?? Str(value, "address") : null;
                var url = Uri.TryCreate(address, UriKind.Absolute, out var parsed) ? parsed : null;
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, $"Using {Str(item, "server")}: {tool}")
                { Surface = tool.Contains("browser", StringComparison.OrdinalIgnoreCase) || tool.Contains("navigate", StringComparison.OrdinalIgnoreCase) ? AgentSurface.Browser : AgentSurface.Activity,
                    Id = id, Url = url, EventKind = RuntimeEventKind.McpCall, NativeType = kind, Detail = Str(item, "server") + "/" + tool });
                break;
            case "mcp_tool_call" when completed:
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, "Connected tool finished")
                { Id = id, NativeType = kind, Detail = Str(item, "server") + "/" + Str(item, "tool") });
                break;
            case "web_search" when started:
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "Searching the web: " + Shorten(Str(item, "query") ?? ""))
                { Id = id, NativeType = kind });
                break;
            case "collab_tool_call":
                HandleCollaboration(item, invocation, started, completed, id);
                break;
            // "reasoning" items are the model's internal reasoning summary and are never shown.
        }
    }

    private static void HandleCollaboration(JsonElement item, AgentInvocation invocation, bool started, bool completed, string id)
    {
        var tool = Str(item, "tool") ?? "";
        var parent = Str(item, "sender_thread_id") ?? "";
        var states = Obj(item, "agents_states");
        var children = new HashSet<string>(StringComparer.Ordinal);
        if (item.TryGetProperty("receiver_thread_ids", out var receivers) && receivers.ValueKind == JsonValueKind.Array)
            foreach (var receiver in receivers.EnumerateArray())
                if (receiver.ValueKind == JsonValueKind.String && receiver.GetString() is { Length: > 0 } child) children.Add(child);
        if (states is { } childStates)
            foreach (var child in childStates.EnumerateObject()) children.Add(child.Name);
        foreach (var child in children.Take(50))
        {
            var state = states is { } map && map.TryGetProperty(child, out var info) && info.ValueKind == JsonValueKind.Object ? Str(info, "status") ?? "" : "";
            var kind = state == "completed" ? RuntimeEventKind.SubAgentCompleted
                : state is "errored" or "failed" ? RuntimeEventKind.Error
                : tool == "spawn_agent" && (started || completed) ? RuntimeEventKind.SubAgentStarted : RuntimeEventKind.Status;
            // Child messages and prompts are agent transcripts, not operational evidence.
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, kind switch
            {
                RuntimeEventKind.SubAgentCompleted => "Sub-agent completed",
                RuntimeEventKind.SubAgentStarted => "Sub-agent started",
                RuntimeEventKind.Error => "Sub-agent failed",
                _ => "Sub-agent " + (state.Length > 0 ? state : "status not reported"),
            }) { EventKind = kind, Id = id + "/" + child, ChildAgent = child, ParentId = parent,
                NativeType = "collab_tool_call", Detail = "Tool: " + tool + "; provider state: " + (state.Length > 0 ? state : "not reported") });
        }
    }

    private static string Capitalize(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}

/// <summary>Validation for values that end up in agent command lines.</summary>
public static partial class ModelName
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/\-]{0,99}$")]
    private static partial Regex Pattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_\-]{0,63}$")]
    private static partial Regex KeyPattern();

    public static bool IsValid(string? model) => model is not null && Pattern().IsMatch(model);

    // Provider routes such as OpenCode's "omniroute/aihorde/AlbedoBase XL (SDXL)" contain spaces and brackets.
    // They are passed as one ArgumentList entry (never through a shell string), so these characters are safe;
    // shell metacharacters (& | ^ % < > ! " and control characters) stay rejected.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._:/\-+()\[\],@']{0,199}$")]
    private static partial Regex RoutePattern();

    /// <summary>Exact provider model route. Wider than <see cref="IsValid"/> for providers that list display-style IDs.</summary>
    public static bool IsValidRoute(string? model) => model is not null && !model.EndsWith(' ') && RoutePattern().IsMatch(model);
    public static bool IsSafeKey(string? key) => key is not null && KeyPattern().IsMatch(key);
}
