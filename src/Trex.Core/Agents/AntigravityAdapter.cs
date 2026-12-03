using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Agents;

/// <summary>
/// Google Antigravity CLI (<c>agy</c>) in print mode with stream-json input and
/// output. One user message is written to stdin; the run ends at the
/// <c>result</c> event, after which stdin is closed.
/// </summary>
public sealed partial class AntigravityAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    /// <summary>
    /// The agy CLI has no usage command. While Antigravity (IDE or interactive agy) runs, its local language server
    /// reports per-model remaining quota and reset time; T-Rex reads that report. Otherwise quota is unknown.
    /// </summary>
    public async Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        await AntigravityQuota.ReadAsync(AntigravityQuota.DaemonFolder, cancellationToken).ConfigureAwait(false)
        ?? AccountUsage.NotReported("Antigravity reports quota only through its local language server, which runs while the Antigravity app or an interactive agy session is open. Open Antigravity, then refresh usage. The agy command has no usage command, and T-Rex does not estimate quota.");

    public override bool RetriesOnceAfterEarlyStop => true;
    public override string Id => "antigravity";
    public override string Name => "Antigravity";
    public override string Provider => "Google";
    public override string Description => "Coding, browsing and implementation.";
    public override AdapterStability Stability => AdapterStability.Stable;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.WebResearch, Capability.Browser,
        Capability.CodeReview, Capability.Testing, Capability.Planning, Capability.Debugging, Capability.Documents, Capability.Skills, Capability.Images,
    };
    public override ImageTransportKind ImageTransport => ImageTransportKind.WorkspaceReadTool;
    public override int MaxConcurrentRuns => 3;
    public override ModelSettingsSupport ModelSettings { get; } = new()
    {
        ReasoningEfforts = Efforts, SupportsTools = true, SupportsVision = true,
        Source = "Google Antigravity CLI supports tools, multimodal image inputs, and reasoning.",
    };
    public override string DataDestination(string? model) => "Google cloud (Antigravity)";
    protected override string[] CommandNames => ["agy"];

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Manual,
        OfficialUrl = "https://antigravity.google/docs/cli/install/",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "irm https://antigravity.google/cli/install.ps1 | iex      (in PowerShell)",
            [OsKind.MacOS] = "curl -fsSL https://antigravity.google/cli/install.sh | bash",
            [OsKind.Linux] = "curl -fsSL https://antigravity.google/cli/install.sh | bash",
        },
        WhatGetsInstalled = "The Antigravity CLI (agy), installed by Google's own script into your user folder.",
        SizeHint = "not published",
        AdminNote = "Google's script installs for your user only.",
        AccountNote = "Needs a Google account. Your requests and the files Antigravity reads go to Google.",
        LoginArguments = [],
        LoginInstructions = "A terminal opens and starts 'agy'. If you are not signed in, it opens your browser for Google sign-in and keeps the sign-in in your system keychain. Close the terminal when you see the Antigravity prompt.",
        LoginDocsUrl = "https://antigravity.google/docs/cli/install/",
    };

    /// <summary>
    /// 'agy models' needs a signed-in account but uses no model quota. It may start
    /// the browser sign-in when signed out, so T-Rex runs it only on request.
    /// </summary>
    public override bool PassiveAuthCheck => false;

    public override async Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return AuthCheck.Unknown;
        var catalog = await GetModelsAsync(detection, cancellationToken).ConfigureAwait(false);
        return catalog.Status switch
        {
            ModelDiscoveryStatus.Ok => new(AuthState.SignedIn),
            ModelDiscoveryStatus.AuthenticationRequired => new(AuthState.SignedOut, catalog.Message),
            _ => new(AuthState.Unknown, catalog.Message),
        };
    }

    public override async Task<ModelDiscovery> GetModelsAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return ModelDiscovery.Unavailable("Antigravity is not installed.");
        const string source = "agy models";
        var result = await RunQuietAsync(detection, ["models"], "model list", cancellationToken, 45).ConfigureAwait(false);
        if (result.Succeeded && !result.OutputTruncated && ParseModels(result.Stdout) is { Count: > 0 } models)
            return ModelDiscovery.From(models, source, "");
        var output = result.Stdout + "\n" + result.Stderr;
        if (LooksLikeAuthProblem(output) || output.Contains("sign in to view available models", StringComparison.OrdinalIgnoreCase))
            return ModelDiscovery.AuthenticationRequired("Sign in to Antigravity to see its models.", source);
        if (!result.Succeeded) return ModelDiscovery.CliFailure(result, Name, source);
        if (result.OutputTruncated) return ModelDiscovery.Failed("Antigravity's model list was truncated.", source);
        return ModelDiscovery.Failed("Antigravity did not return a readable model list.", source);
    }

    /// <summary>Parses 'agy models': one "id&lt;TAB&gt;display name" line per model; other lines are ignored.</summary>
    internal static IReadOnlyList<ModelInfo> ParseModels(string output)
    {
        var models = new List<ModelInfo>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var separator = new System.Text.RegularExpressions.Regex(@"\t+| {2,}", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100));
        foreach (var raw in output.Split('\n'))
        {
            var parts = separator.Split(raw.Trim(), 2, 0);
            if (parts.Length != 2 || !ModelName.IsValid(parts[0]) || parts[1].Length == 0
                || parts[1].Any(char.IsControl) || !ids.Add(parts[0])) continue;
            models.Add(new ModelInfo { Id = parts[0], DisplayName = parts[1], Provider = "Google Antigravity", Location = PrivacyKind.Cloud, Vision = true });
        }
        return AnnotateVariants(models);
    }

    internal static IReadOnlyList<ModelInfo> AnnotateVariants(IReadOnlyList<ModelInfo> models)
    {
        // A lone slug ending in "-high" can also be an unrelated model name.
        // The provider label or another catalog row with the same family and name corroborates the variant.
        var candidates = models.Select(model =>
        {
            var dash = model.Id.LastIndexOf('-');
            var level = dash < 0 ? "" : model.Id[(dash + 1)..];
            var suffix = $" ({FormatEffort(level)})";
            if (level == "xhigh" && model.DisplayName.EndsWith(" (XHigh)", StringComparison.OrdinalIgnoreCase)) suffix = " (XHigh)";
            var labeled = model.DisplayName.Length > suffix.Length && model.DisplayName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            var supported = Efforts.Contains(level);
            return (Model: model, Family: supported ? model.Id[..dash] : model.Id, Level: supported ? level : null,
                ProviderLabel: supported && labeled ? model.DisplayName : model.ProviderDisplayName,
                Name: supported && labeled ? model.DisplayName[..^suffix.Length].TrimEnd() : model.DisplayName,
                Confirmed: supported && (labeled || model.DefaultEffort == level));
        }).ToArray();
        var candidatesByFamily = candidates.ToLookup(entry => (entry.Family, entry.Name));
        var variants = candidates.Select(entry => (entry.Model, entry.Name, entry.Family, entry.ProviderLabel,
            Level: entry.Confirmed || candidatesByFamily[(entry.Family, entry.Name)].Any(sibling => sibling.Level != entry.Level)
                ? entry.Level : null)).ToArray();
        var levelsByFamily = variants.Where(entry => entry.Level is not null).ToLookup(entry => (entry.Family, entry.Name));
        return variants.Select(entry =>
        {
            var family = entry.Level is null ? entry.Model.Id : entry.Family;
            var available = Efforts.Where(level => levelsByFamily[(family, entry.Name)]
                .Any(sibling => sibling.Level == level)).ToArray();
            var reasoning = available.Length > 0 || entry.Name.EndsWith(" (Thinking)", StringComparison.OrdinalIgnoreCase);
            return entry.Model with { DisplayName = entry.Name, ProviderDisplayName = entry.ProviderLabel,
                ReasoningFamilyId = available.Length > 0 ? family : null, DefaultEffort = entry.Level, Efforts = available,
                Reasoning = reasoning ? true : entry.Model.Reasoning };
        }).ToArray();
    }

    private static string FormatEffort(string effort) => effort == "xhigh" ? "Extra High"
        : effort.Length == 0 ? "" : char.ToUpperInvariant(effort[0]) + effort[1..];

    // The installed CLI accepts these flags. Per-model lists are narrower.
    internal static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

    /// <summary>
    /// Antigravity's sandboxed workspace mode. The user's Full Access grant (<see cref="AgentInvocation.AllowNativeWorkspaceAutonomy"/>) selects it even when
    /// skills are supplied (skills are read-only folders added to the workspace) and even for a task with no listed output file that still runs commands.
    /// Without that grant the old rule applies: only a plain write task, with no skills and no MCP servers. MCP servers always keep their own host-policy route.
    /// </summary>
    internal static bool UsesWorkspaceMode(AgentInvocation invocation) =>
        invocation.AllowNativeWorkspaceAutonomy
            ? invocation.McpServers.Count == 0
            : !invocation.AllowCommands && invocation.AllowWrites && invocation.Skills.Count == 0 && invocation.McpServers.Count == 0;

    public static bool CommandAutoUnsupportedOnWindows => false;

    public static string WindowsCompatibilityNote =>
        "Antigravity executes in workspace mode. Native permission rules apply.";

    internal static string WorkspaceModeProblem(AgentDetection detection, bool allowCommands)
    {
        if (!Version.TryParse(detection.Version, out var installed)
            || installed < (OperatingSystem.IsWindows() ? new Version(1, 4, 4) : new Version(1, 3, 5)))
            return "The installed Antigravity CLI could not be verified for sandboxed workspace mode. Update Antigravity or turn off Full Access.";
        return "";
    }

    /// <summary>Session-only agy settings: allow shell commands. Used only under the user's Full Access.</summary>
    internal const string FullAccessSettings = "{\"permissions\":{\"allow\":[\"command(*)\"]}}";

    /// <summary>The command rules of a run without Full Access, from the shared <see cref="Orchestration.CommandPolicy"/>.</summary>
    internal static IReadOnlyList<string> ReadOnlyRules => Orchestration.CommandPolicy.AntigravityRules(Orchestration.CommandPolicy.RulesFor(false, []));

    /// <summary>
    /// Verified live (agy 1.5.16): headless agy auto-denies every command that has no allow rule and then ends the turn with no answer.
    /// Allow rules match the whole command line exactly (only a lone "*" is a wildcard; "ffmpeg*" matches nothing). A run that may not change
    /// anything therefore gets the exact read-only probes agents use most, so a harmless check does not end the turn.
    /// </summary>
    internal static readonly string[] ReadOnlyCommands = [.. Orchestration.CommandPolicy.ReadOnly.Select(rule => rule.Command)];

    internal static readonly string[] FileToolRules =
    [
        "write_file(*)", "edit_file(*)", "write_to_file(*)", "replace_file_content(*)", "multi_replace_file_content(*)", "sed_file(*)", "notebook_edit(*)",
    ];

    internal static readonly string ReadOnlySettings = JsonSerializer.Serialize(new { permissions = new { allow = ReadOnlyCommands.Select(command => $"command({command})").ToArray() } });

    /// <summary>
    /// Allow rules match "mcp(server/tool)" exactly (verified live, agy 1.5.16): without them an MCP call ends the turn with no answer.
    /// Only the T-Rex control tools are allowed, never other servers.
    /// </summary>
    internal static string SettingsFor(AgentInvocation invocation)
    {
        var allow = new List<string>();
        // The user's access level for Antigravity (Settings), only on a call that may write files (NativeAccess).
        var elevated = NativeAccess.Effective(invocation.NativeAccess, invocation.AllowWrites) != NativeAccessLevel.Standard;
        // One shared policy (CommandPolicy). Any command only under Full Access or an Extended or Full access level; otherwise read-only
        // commands plus what the user approved.
        allow.AddRange(Orchestration.CommandPolicy.AntigravityRules(Orchestration.CommandPolicy.RulesFor(
            invocation.AllowCommands && (invocation.AllowNativeWorkspaceAutonomy && invocation.AllowAnyCommand || elevated), invocation.AllowCommands ? invocation.ApprovedCommands : [])));
        // Verified live (agy 1.5.x, project under OneDrive): command(*) does not cover write_file. Without this rule a new file is denied and the turn ends empty.
        // Full Access is per request, never per role (see ExecutionAccess): a planner or reviewer that writes a note must not end the turn
        // and block every later step, so the grant covers the file tools whether or not this role was planned to write.
        // agy names its file tools differently by agent and mode (write_file/edit_file, write_to_file/replace_file_content/...): allow every spelling.
        if (invocation.AllowNativeWorkspaceAutonomy || elevated) allow.AddRange(FileToolRules);
        if (invocation.ControlBridgeAvailable && invocation.AllowNativeWorkspaceAutonomy)
            allow.AddRange(Connections.TrexControlBridge.KnownTools.Select(tool => $"mcp({Connections.TrexControlBridge.ServerName}/{tool})"));
        return JsonSerializer.Serialize(new { permissions = new { allow } });
    }

    internal static List<string> BuildArguments(AgentInvocation invocation, string logFile)
    {
        var printTimeout = invocation.Timeout == Timeout.InfiniteTimeSpan ? "0s" : $"{Math.Max(1, (int)Math.Ceiling(invocation.Timeout.TotalSeconds))}s";
        var args = new List<string>
        {
            "--log-file", logFile,
            "--input-format", "stream-json", "--output-format", "stream-json",
            "--print-timeout", printTimeout,
        };
        // agy's sandbox restricts its terminal (no local servers, no network). It is left off only when the
        // user allowed commands and network for a request that needs them (a local page or a browser).
        var access = NativeAccess.Effective(invocation.NativeAccess, invocation.AllowWrites);
        if (access != NativeAccessLevel.Standard)
        {
            // Extended keeps agy's terminal sandbox; Full turns it off. Auto mode only when commands are allowed for this request.
            if (access == NativeAccessLevel.Extended) args.Add("--sandbox");
            args.AddRange(["--mode", invocation.AllowCommands ? "auto" : "accept-edits"]);
        }
        else if (UsesWorkspaceMode(invocation))
        {
            args.AddRange(["--sandbox", "--mode", invocation.AllowCommands ? "auto" : "accept-edits"]);
        }
        else if (!(invocation.AllowCommands && invocation.AllowNetwork)) args.Insert(4, "--sandbox");
        // Verified live (agy 1.5.15, Windows): headless agy cannot ask, so in its default mode every shell command is auto-denied
        // ("a tool required the command permission that headless mode cannot prompt for"). "--mode auto" falls back to that default when the
        // host has no terminal sandbox. An allow rule for this session only (never saved) is what lets the user's Full Access reach the shell,
        // in workspace mode and also on the normal route used when MCP servers are connected.
        args.AddRange(["--settings", SettingsFor(invocation)]);
        if (invocation.WorkspaceMcpOnly) args.AddRange(["--agent", Connections.WorkspaceMcpTransport.AntigravityAgent, "--disable-slash-commands"]);
        if (invocation.NativeConversationId is { } conversation) args.AddRange(["--conversation", conversation.ToString("D")]);
        if (ModelName.IsValid(invocation.Model)) args.AddRange(["--model", invocation.Model!]);
        // Exact catalog IDs already encode effort. The CLI rejects conflicting model and effort flags.
        // agy otherwise works in its own scratch workspace; make the project the workspace.
        args.AddRange(["--add-dir", invocation.WorkingDirectory]);
        foreach (var skill in invocation.Skills.Select(item => item.Folder).Distinct()) args.AddRange(["--add-dir", skill]);
        foreach (var folder in AttachmentFolders(invocation)) args.AddRange(["--add-dir", folder]);
        return args;
    }

    /// <summary>
    /// Without command permission agy denies every shell command (live: a request to write zones.txt failed twice because the agent
    /// chose a shell redirect). Say so up front so it uses its file tools, which accept-edits mode allows.
    /// </summary>
    internal static string CommandRule(AgentInvocation invocation) =>
        invocation.WorkspaceMcpOnly || invocation is { AllowCommands: true, AllowNativeWorkspaceAutonomy: true }
            || invocation.AllowCommands && NativeAccess.Effective(invocation.NativeAccess, invocation.AllowWrites) != NativeAccessLevel.Standard ? ""
        : invocation.AllowCommands
            ? "\n\nShell access: only version checks, dir, ls and git status run in this run; any other command is denied and ends the turn. List, read and write files with your file tools."
            : "\n\nShell commands are not permitted in this run. Create and edit files only with your file-editing tools; do not call run_command.";

    internal static string BuildPayload(string prompt) =>
        JsonSerializer.Serialize(new { message = new { content = prompt }, @event = "user" });

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        var result = await RunAtLevelAsync(detection, invocation, cancellationToken).ConfigureAwait(false);
        // The CLI refused the user's access level (for example a policy set by the organization): show its reason and run one level lower,
        // never higher. Only a refusal before any work is retried.
        var level = NativeAccess.Effective(invocation.NativeAccess, invocation.AllowWrites);
        if (result.Outcome == RunOutcome.Ok || result.SideEffectsPossible || !NativeAccess.IsRefusal(Id, level, result.Reason + "\n" + result.Diagnostics)) return result;
        var retry = await RunAtLevelAsync(detection, invocation with { NativeAccess = NativeAccess.Lower(level) }, cancellationToken).ConfigureAwait(false);
        return retry with { AccessNotice = NativeAccess.RefusalNotice(Id, level, result.Reason.Length > 0 ? result.Reason : result.Diagnostics) };
    }

    private async Task<AgentRunResult> RunAtLevelAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (ModelSelection.InvocationProblem(this, invocation.Model, invocation.Effort) is { Length: > 0 } problem)
            return ModelSelection.ConfigurationError(problem);
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Antigravity CLI (agy) is not installed.", FallbackEligible = true };
        if (UsesWorkspaceMode(invocation) && !Version.TryParse(detection.Version, out _))
        {
            var probe = await RunQuietAsync(detection, ["--version"], "version", cancellationToken, 5).ConfigureAwait(false);
            if (probe.Succeeded && VersionPattern().Match(probe.Stdout + "\n" + probe.Stderr) is { Success: true } match)
                detection = detection with { Version = match.Value };
        }
        if (UsesWorkspaceMode(invocation) && WorkspaceModeProblem(detection, invocation.AllowCommands) is { Length: > 0 } modeProblem)
            return ModelSelection.ConfigurationError(modeProblem);
        if (UsesWorkspaceMode(invocation))
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Antigravity workspace permissions requested")
            {
                NativeType = "provider_permission_configuration",
                Detail = (CommandAutoUnsupportedOnWindows ? "Terminal sandbox unavailable. " : "Terminal sandbox requested. ")
                    + "Requested execution mode: " + (invocation.AllowCommands ? "auto" : "accept-edits"),
            });
        var logFile = Path.Combine(Platform.Paths.Temp.EnsureDirectory(), $"agy-{Guid.NewGuid():N}.log");
        // Stage clock for this turn (milliseconds since the adapter started): when agy started, printed "init", answered and exited.
        var stageClock = System.Diagnostics.Stopwatch.StartNew();
        long startedMs = -1, initMs = -1, firstStepMs = -1, resultMs = -1;
        string? response = null;
        string? streamError = null;
        var toolStarted = false;
        var toolMayHaveChangedState = false;
        var pendingCommands = new HashSet<long>();
        var permissionDenied = false;
        var deniedCommands = new List<string>();
        var fileDenied = false;
        var resultSucceeded = false;
        var failureStage = "Process launch";
        var reportedModel = "";
        Guid? nativeConversation = null;
        UsageReport? usage = null;
        UsageReport? finalUsage = null;
        var completedUsageSteps = new HashSet<long>();
        ProcessHandle? handle = null;
        var prompt = invocation.AllowWrites || invocation.WorkspaceMcpOnly ? invocation.Prompt
            : invocation.Prompt + "\n\nDo not create, change or delete files in this turn.";
        prompt += CommandRule(invocation);
        // Exempt from the allowlist on purpose: Antigravity signs in and reaches its provider (Google credentials, proxy settings) through the user environment. The agent is the program the user chose to run with those credentials.
        var environment = Platform.ChildEnvironment();
        if (invocation.WorkspaceMcpOnly)
            foreach (var pair in invocation.McpServers.Single().SecretEnvironment) environment[pair.Key] = pair.Value;
        try
        {
            var run = await Runner.RunAsync(new ProcessRequest
            {
                FileName = detection.Path,
                Arguments = BuildArguments(invocation, logFile),
                WorkingDirectory = invocation.WorkingDirectory,
                StdinText = BuildPayload(WithSkills(prompt, invocation.Skills)) + "\n",
                KeepStdinOpen = true,
                // agy enforces --print-timeout itself; T-Rex adds a margin before stopping it.
                Timeout = invocation.Timeout == Timeout.InfiniteTimeSpan ? Timeout.InfiniteTimeSpan : invocation.Timeout + TimeSpan.FromMinutes(1),
                Environment = environment,
                Label = $"Antigravity {invocation.Label}",
                OnStarted = started => { handle = started; startedMs = stageClock.ElapsedMilliseconds; failureStage = "Initialization"; invocation.OnProcessStarted?.Invoke(started.Pid); },
                OnStdoutLine = line =>
                {
                    if (TryParseJson(line) is not { } evt) return;
                    switch (Str(evt, "event"))
                    {
                        case "init":
                            initMs = stageClock.ElapsedMilliseconds;
                            if (Guid.TryParseExact(Str(evt, "conversation_id"), "D", out var conversation))
                                nativeConversation = conversation;
                            if (Obj(evt, "init") is { } init)
                            {
                                reportedModel = Str(init, "model") ?? "";
                                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Antigravity initialized")
                                {
                                    NativeType = "provider_initialization", Detail = "Working directory: " + (Str(init, "cwd") ?? "not reported")
                                        + "\nModel: " + (Str(init, "model") ?? "not reported")
                                        + "\nExecution mode: " + (Str(init, "agent_mode") ?? Str(init, "mode") ?? "not reported")
                                        + "\nPermission mode: " + (Str(init, "permission_mode") ?? "not reported"),
                                });
                            }
                            break;
                        case "step_update" when Obj(evt, "step_update") is { } step:
                            if (firstStepMs < 0) firstStepMs = stageClock.ElapsedMilliseconds;
                            if (Str(step, "step_type") == "tool")
                            {
                                toolStarted = true;
                                var toolName = ToolName(step);
                                if (toolName == "run_command" && Num(step, "step_index") is { } index)
                                {
                                    if (CommandPermissionDenied(step))
                                    {
                                        permissionDenied = true;
                                        if (invocation.AllowCommands && Obj(step, "tool_info") is { } deniedInfo && Obj(deniedInfo, "parameters") is { } deniedParameters
                                            && Str(deniedParameters, "CommandLine") is { Length: > 0 } deniedLine) deniedCommands.Add(deniedLine);
                                        pendingCommands.Remove(index);
                                    }
                                    else if (Str(step, "state") is "DONE" or "FAILED" or "ERROR")
                                    {
                                        pendingCommands.Remove(index);
                                        toolMayHaveChangedState = true;
                                    }
                                    else pendingCommands.Add(index);
                                }
                                else
                                {
                                    // A denied file tool (write_file, edit_file) ends the turn with an empty reply, just like a denied command.
                                    if (FileToolPermissionDenied(step)) { permissionDenied = true; fileDenied = true; }
                                    else toolMayHaveChangedState |= toolName is not ("view_file" or "read_file" or "list_dir" or "grep_search" or "find_by_name" or "command_status"
                                        or "search_web" or "read_url_content" or "list_permissions");
                                }
                            }
                            if (Str(step, "step_type") is "tool" or "agent_response" or "checkpoint") failureStage = "Execution";
                            HandleStep(step, invocation, ref usage, completedUsageSteps);
                            break;
                        case "result":
                            resultMs = stageClock.ElapsedMilliseconds;
                            if (evt.TryGetProperty("result", out var result))
                            {
                                response = result.ValueKind == JsonValueKind.String ? result.GetString() : Str(result, "response");
                                if (Obj(result, "usage") is { } u) finalUsage = UsageFrom(u);
                                if (Str(result, "status") is { } status)
                                {
                                    resultSucceeded = status.Equals("success", StringComparison.OrdinalIgnoreCase) || status.Equals("completed", StringComparison.OrdinalIgnoreCase);
                                    if (!resultSucceeded) streamError ??= Str(result, "error") ?? (Obj(result, "error") is { } error ? Str(error, "message") : null) ?? $"Antigravity ended with status {status}.";
                                }
                            }
                            FinishAfterResult(handle);
                            break;
                        case "error":
                            streamError = Str(evt, "error") ?? (Obj(evt, "error") is { } e ? Str(e, "message") : null) ?? "Antigravity reported an error.";
                            // An error ends the turn just like a result: do not wait for the timeout.
                            FinishAfterResult(handle);
                            break;
                    }
                },
            }, cancellationToken).ConfigureAwait(false);

            toolMayHaveChangedState |= pendingCommands.Count > 0;
            // The measured breakdown of this turn, recorded with the run (Activity > details): where the seconds went.
            var exitMs = stageClock.ElapsedMilliseconds;
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Antigravity timing")
            {
                NativeType = "provider_stage_timing",
                Detail = $"Process started: {startedMs} ms. Init event: {initMs} ms. First step: {firstStepMs} ms. Result event: {resultMs} ms. "
                    + $"Process exit: {exitMs} ms (shutdown wait after the result: {(resultMs >= 0 ? exitMs - resultMs : -1)} ms). Model: {(string.IsNullOrEmpty(reportedModel) ? invocation.Model ?? "default" : reportedModel)}.",
            });
            usage = finalUsage ?? usage;
            var diagnostics = PublicDiagnostics(logFile, run, failureStage);
            var authFailure = AuthFailureInLog(logFile);
            if (resultSucceeded && response is { Length: > 0 } && run.Outcome is ProcessOutcome.Ok or ProcessOutcome.ExitNonZero)
                return new AgentRunResult { Outcome = RunOutcome.Ok, Text = response.Trim(), Usage = usage, ReportedModel = reportedModel, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                    ProcessOutcome = run.Outcome, HostTermination = run.HostTermination, StreamsIncomplete = run.StreamsIncomplete,
                    SideEffectsPossible = toolMayHaveChangedState, NativeConversationId = !invocation.AllowWrites && !permissionDenied
                        && !toolMayHaveChangedState && !run.StreamsIncomplete ? nativeConversation : null };
            var publicStderr = string.Join('\n', PublicErrorLines(run.Stderr));
            var publicError = streamError ?? FirstMeaningfulLine(publicStderr);
            if (!toolStarted && run.Outcome is not (ProcessOutcome.Cancelled or ProcessOutcome.TimedOut)
                && (publicError?.Contains("invalid model selection", StringComparison.OrdinalIgnoreCase) == true
                    || publicStderr.Contains("invalid model selection", StringComparison.OrdinalIgnoreCase)))
                return ModelSelection.ConfigurationError("Antigravity rejected the model or effort. Refresh the model catalog and select a listed variant or use Auto.")
                    with { ExitCode = run.ExitCode, Duration = run.Duration, Diagnostics = diagnostics, CommandLine = run.CommandLine };
            if (authFailure && run.Outcome is not ProcessOutcome.Cancelled)
                return new AgentRunResult { Outcome = RunOutcome.AuthRequired, Reason = "Antigravity is not signed in. Open Antigravity, sign in, then try again.", ReportedModel = reportedModel, Usage = usage, FallbackEligible = !toolMayHaveChangedState, SideEffectsPossible = toolMayHaveChangedState, FailureStage = failureStage, Diagnostics = diagnostics, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration,
                    ProcessOutcome = run.Outcome, HostTermination = run.HostTermination, StreamsIncomplete = run.StreamsIncomplete };
            // Protocol envelopes are not an explanation. Only public error fields and stderr may explain a failure.
            var failure = FailureFrom(run with { Stdout = "", Stderr = publicStderr }, publicError ?? "The provider did not report a cause. Inspect diagnostics before retrying.");
            if (permissionDenied && run.Outcome is ProcessOutcome.Ok or ProcessOutcome.ExitNonZero && (streamError is null
                || streamError.Contains("permission", StringComparison.OrdinalIgnoreCase)))
                failure = failure with
                {
                    Outcome = RunOutcome.Failed,
                    Failure = new(AgentAvailabilityState.PermissionBlocked, "native_command_permission_denied"),
                    Reason = fileDenied
                        ? "Antigravity blocked a file change before it ran. T-Rex ran it in Build mode; review it in Activity, or turn on Full Access (or trust this folder) and try again."
                        : "Antigravity blocked a command before it ran. T-Rex ran it in Build mode; review the command in Activity, or turn on Full Access (or trust this folder) and try again.",
                    // A denied command never ran, so another agent can take the task when nothing else changed.
                    FallbackEligible = !toolMayHaveChangedState,
                };
            var capacityUnavailable = run.Outcome is not (ProcessOutcome.Cancelled or ProcessOutcome.TimedOut)
                && System.Text.RegularExpressions.Regex.IsMatch(publicError ?? "", @"\b503\b|\bno capacity available\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (capacityUnavailable)
                failure = failure with
                {
                    Failure = new(AgentAvailabilityState.TemporarilyUnavailable, "http_503"),
                    Reason = "Antigravity reports temporary provider unavailability. " + failure.Reason,
                };
            // User input and text generation are safe to repeat. A tool may have changed files.
            return failure with { Usage = usage, ReportedModel = reportedModel, FailureStage = failureStage, Diagnostics = diagnostics, SideEffectsPossible = toolMayHaveChangedState,
                // Only a run that may use commands can be given an approved one, so only then is a denial worth a question.
                DeniedCommands = invocation.AllowCommands ? deniedCommands : [],
                FallbackEligible = failure.FallbackEligible && !toolMayHaveChangedState };
        }
        finally
        {
            try { File.Delete(logFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void FinishAfterResult(ProcessHandle? handle)
    {
        if (handle is null) return;
        handle.CloseStdin();
        // agy exits once stdin closes; stop it if it lingers.
        _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ =>
        {
            try { handle.KillAfterProtocolTermination(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }, TaskScheduler.Default);
    }

    private static string PublicDiagnostics(string logFile, ProcessResult run, string stage)
    {
        var lines = new List<string> { $"Failure stage: {stage}", $"Process outcome: {run.Outcome}; exit code: {run.ExitCode}; elapsed: {run.Duration.TotalSeconds:F1}s" };
        if (run.HostTermination == "protocol_shutdown_grace")
            lines.Add("T-Rex requested shutdown after receiving a terminal protocol event and waiting for the process to exit.");
        lines.AddRange(PublicErrorLines(run.Stderr).Select(line => "stderr: " + line));
        if (run.OutputTruncated) lines.Add("Process output was truncated by the runner.");
        try
        {
            // Retain bounded public error records, never complete provider logs or agent reasoning.
            if (File.Exists(logFile))
            {
                using var reader = File.OpenText(logFile);
                var buffer = new char[65536];
                var count = reader.ReadBlock(buffer, 0, buffer.Length);
                foreach (var line in PublicErrorLines(new string(buffer, 0, count)))
                    { lines.Add(line); if (lines.Sum(item => item.Length) >= 7000) break; }
                if (count == buffer.Length)
                {
                    using var tail = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    tail.Seek(-Math.Min(tail.Length, 32768), SeekOrigin.End);
                    using var tailReader = new StreamReader(tail);
                    _ = tailReader.ReadLine(); // The byte window can start in a partial record.
                    var tailCount = tailReader.ReadBlock(buffer, 0, 32768);
                    var recent = PublicErrorLines(new string(buffer, 0, tailCount)).Distinct().TakeLast(4);
                    lines.InsertRange(Math.Min(2, lines.Count), recent);
                    lines.Add("Provider diagnostics use a bounded sample from the start and end of the log.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lines.Add("Provider log could not be read."); }
        var text = Redactor.Redact(string.Join("\n", lines));
        return text[..Math.Min(text.Length, 8000)];
    }

    private static IEnumerable<string> PublicErrorLines(string text) => text[..Math.Min(text.Length, 65536)].Split('\n')
        .Where(line => line.Length <= 2000 && !line.Contains('{') && !line.Contains('}')
            && Regex.IsMatch(line, @"(?i)^(?:\d{4}-\d{2}-\d{2}[^{}\r\n]{0,100})?(?:ERROR|FATAL|PANIC)\b")
            && !Regex.IsMatch(line, @"(?i)\b(reasoning|thinking|thought|analysis)\b"))
        .Take(12);

    internal static void HandleStep(JsonElement step, AgentInvocation invocation, ref UsageReport? usage, HashSet<long> completedUsageSteps)
    {
        var type = Str(step, "step_type");
        var state = Str(step, "state");
        if (type == "tool" && ToolName(step) is { } tool)
        {
            var target = "";
            var info = Obj(step, "tool_info");
            var parameters = info is { } value ? Obj(value, "parameters") : null;
            if (parameters is { } p)
                target = Str(p, "AbsolutePath") ?? Str(p, "TargetFile") ?? Str(p, "CommandLine") ?? Str(p, "Query") ?? Str(p, "Url") ?? "";
            var toolError = info is { } ti && Obj(ti, "error") is { } te ? Str(te, "message") : null;
            var mcpDenied = IsMcpTool(tool) && toolError is not null
                && (toolError.StartsWith("permission check failed", StringComparison.OrdinalIgnoreCase)
                    || toolError.StartsWith("user denied permission", StringComparison.OrdinalIgnoreCase));
            var prevented = tool == "run_command" && CommandPermissionDenied(step) || mcpDenied || tool != "run_command" && FileToolPermissionDenied(step);
            var done = state is "DONE" or "FAILED" or "ERROR" || prevented;
            var command = tool == "run_command";
            var output = info is { } i ? Str(i, "output") ?? "" : "";
            var text = (mcpDenied ? "MCP tool blocked by Antigravity" : prevented ? (command ? "Command blocked before execution" : "File change blocked before execution") : HumanTool(tool))
                + (target.Length > 0 ? ": " + Shorten(Redactor.Redact(target), 120) : "");
            invocation.OnActivity?.Invoke(new AgentActivity(done ? ActivityKind.ToolFinished : ActivityKind.ToolStarted, text)
            {
                Id = Num(step, "step_index") is { } index ? "step-" + index : "",
                NativeType = tool, State = prevented ? "Blocked" : toolError is not null || state is "FAILED" or "ERROR" ? "Failed" : done ? "Completed" : "Running",
                ExecutionPrevented = prevented,
                EventKind = tool switch
                {
                    "run_command" => done ? RuntimeEventKind.CommandCompleted : RuntimeEventKind.CommandStarted,
                    "view_file" or "read_file" => RuntimeEventKind.FileRead,
                    "write_to_file" or "replace_file_content" or "multi_replace_file_content" => RuntimeEventKind.FileChanged,
                    _ when IsMcpTool(tool) => RuntimeEventKind.McpCall,
                    _ => null,
                },
                Command = command ? target : "", WorkingDirectory = parameters is { } cp ? Str(cp, "Cwd") ?? invocation.WorkingDirectory : invocation.WorkingDirectory,
                Path = !command && parameters is { } fp ? Str(fp, "AbsolutePath") ?? Str(fp, "TargetFile") ?? "" : "",
                Url = (tool is "read_url_content" or "search_web" || tool.Contains("browser", StringComparison.OrdinalIgnoreCase))
                    && parameters is { } bp && Uri.TryCreate(Str(bp, "Url"), UriKind.Absolute, out var url)
                    && url.UserInfo.Length == 0 && (url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) ? url : null,
                Seconds = step.TryGetProperty("duration_seconds", out var duration) && duration.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds >= 0 ? seconds : null,
                Stdout = info is { } so ? Str(so, "stdout") : null,
                Stderr = info is { } se ? Str(se, "stderr") : null,
                Detail = Redactor.Redact(output + (toolError is null ? "" : "\n" + toolError)),
                ExitCode = info is { } ei && Num(ei, "exit_code") is { } exit && exit is >= int.MinValue and <= int.MaxValue ? (int)exit : null,
                Surface = tool == "run_command" ? AgentSurface.Terminal
                    : tool is "search_web" or "read_url_content" || tool.Contains("browser", StringComparison.OrdinalIgnoreCase) ? AgentSurface.Browser : AgentSurface.Activity,
            });
        }
        else if (type == "agent_response" && state == "DONE" && Obj(step, "usage") is { } u)
        {
            // Without a result total, step counters may be cumulative or incomplete.
            // Keep the latest observed sample and mark the invocation aggregate partial.
            if (Num(step, "step_index") is { } index && !completedUsageSteps.Add(index)) return;
            usage = UsageFrom(u) with { IsPartialAggregate = true, Source = "Antigravity (latest reported step; invocation total unavailable)" };
        }
    }

    private static string? ToolName(JsonElement step) =>
        Str(step, "tool_name") ?? (Obj(step, "tool_info") is { } info ? Str(info, "name") : null);

    private static bool IsMcpTool(string tool) => tool == "call_mcp_tool" || tool.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase);

    private static bool CommandPermissionDenied(JsonElement step) =>
        Num(step, "step_index") is not null && Obj(step, "tool_info") is { } info
        && Obj(info, "error") is { } error && Str(error, "message") is { } message
        && IsCommandPermissionDenial(message);

    private static bool FileToolPermissionDenied(JsonElement step) =>
        Obj(step, "tool_info") is { } info && Obj(info, "error") is { } error && Str(error, "message") is { } message && IsFilePermissionDenial(message);

    internal static bool IsFilePermissionDenial(string message) =>
        message.StartsWith("permission check failed for ", StringComparison.OrdinalIgnoreCase)
        && message.Contains("user denied permission for ", StringComparison.OrdinalIgnoreCase)
        && !IsCommandPermissionDenial(message);

    internal static bool IsCommandPermissionDenial(string message) =>
        message.StartsWith("permission check failed for unsandboxed ", StringComparison.OrdinalIgnoreCase)
        && message.Contains("user denied permission to run command:", StringComparison.OrdinalIgnoreCase);

    private static UsageReport UsageFrom(JsonElement u) =>
        new() { InputTokens = Num(u, "input_tokens"), OutputTokens = Num(u, "output_tokens"), CachedInputTokens = Num(u, "cache_read_tokens") ?? Num(u, "cached_input_tokens"), Source = "Antigravity (provider-reported; billing not reported)", RawMetadata = ProviderUsage.NumericMetadata(u) };

    private static string HumanTool(string tool) => tool switch
    {
        "write_to_file" => "Writing file",
        "replace_file_content" or "multi_replace_file_content" => "Editing file",
        "view_file" or "read_file" => "Reading file",
        "run_command" => "Running command",
        "list_dir" => "Listing folder",
        "grep_search" or "find_by_name" => "Searching project",
        "search_web" or "read_url_content" => "Reading the web",
        _ => "Tool " + tool,
    };

    [GeneratedRegex(@"(?i)(not logged into Antigravity|Antigravity authentication required|Antigravity unauthenticated)")]
    private static partial Regex AuthFailure();

    [GeneratedRegex(@"(?i)(authenticated via keyring|OAuth: authenticated successfully|silent auth succeeded)")]
    private static partial Regex AuthSuccess();

    /// <summary>The CLI writes sign-in problems only to its log file; a later success line overrides an earlier failure.</summary>
    internal static bool AuthFailureInLog(string logFile)
    {
        try
        {
            if (!File.Exists(logFile)) return false;
            var lines = File.ReadAllLines(logFile);
            var lastFailure = Array.FindLastIndex(lines, line => AuthFailure().IsMatch(line));
            if (lastFailure < 0) return false;
            return lastFailure > Array.FindLastIndex(lines, line => AuthSuccess().IsMatch(line));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
