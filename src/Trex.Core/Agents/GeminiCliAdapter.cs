using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>
/// Google Gemini CLI in non-interactive mode: prompt on stdin, one JSON
/// document (<c>--output-format json</c>) on stdout.
/// </summary>
public sealed class GeminiCliAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform), IAccountUsageSource
{
    /// <summary>Gemini CLI shows quota only inside its interactive /stats view; per-run tokens come from T-Rex runs.</summary>
    public Task<AccountUsage> GetAccountUsageAsync(AgentDetection detection, CancellationToken cancellationToken) =>
        Task.FromResult(AccountUsage.NotReported("Gemini CLI shows quota only in its interactive /stats view and gives no machine-readable usage. Tokens from T-Rex runs are shown below."));

    public override string Id => "gemini-cli";
    public override string Name => "Gemini CLI";
    public override string Provider => "Google";
    public override string Description => "Research, coding and large-context reading.";
    public override ImageTransportKind ImageTransport => ImageTransportKind.WorkspaceReadTool;
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.WebResearch, Capability.CodeReview,
        Capability.Planning, Capability.Debugging, Capability.Documents, Capability.Images, Capability.Skills,
    };
    public override string DataDestination(string? model) => "Google cloud (Gemini)";
    public override ModelSettingsSupport ModelSettings { get; } = new()
    {
        SupportsTools = true, SupportsVision = true,
        Source = "Gemini CLI image files exposed through --include-directories for native file inspection; per-model vision remains catalog-dependent.",
    };
    protected override string[] CommandNames => ["gemini"];
    protected override string? NpmPackage => "@google/gemini-cli";

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Npm,
        NpmPackage = "@google/gemini-cli",
        OfficialUrl = "https://github.com/google-gemini/gemini-cli#-installation",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "npm install -g @google/gemini-cli",
            [OsKind.MacOS] = "npm install -g @google/gemini-cli   (or: brew install gemini-cli)",
            [OsKind.Linux] = "npm install -g @google/gemini-cli",
        },
        WhatGetsInstalled = "The Gemini CLI (npm package @google/gemini-cli) in your npm global folder.",
        SizeHint = "about 150 MB",
        AdminNote = "Usually no administrator rights. On macOS/Linux, npm needs them only if Node.js was installed system-wide.",
        AccountNote = "Needs a Google account (free tier available) or a Gemini API key. Your requests and the files it reads go to Google.",
        LoginArguments = [],
        LoginInstructions = "A terminal opens and starts 'gemini'. Choose 'Login with Google' and finish in your browser; Gemini CLI stores the sign-in itself. Close the terminal afterwards.",
        LoginDocsUrl = "https://github.com/google-gemini/gemini-cli#-authentication-options",
    };

    public override Task<AuthCheck> CheckAuthAsync(AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return Task.FromResult(AuthCheck.Unknown);
        var markers = AuthFromMarkers(Path.Combine(UserHome, ".gemini"), name => HasEnvironment(name));
        // Marker files only show that a sign-in exists. A recorded provider refusal overrides them.
        return Task.FromResult(markers.State == AuthState.SignedIn && RecentRejection(detection.Version) is { Length: > 0 } rejection
            ? new AuthCheck(AuthState.Unusable, rejection, markers.Identity) : WithConfirmation(markers, RecentlyVerified(detection.Version)));
    }

    /// <summary>
    /// Gemini CLI has no sign-in status command. T-Rex reads only which sign-in
    /// method is selected in ~/.gemini/settings.json, whether the matching key
    /// variable is set, and whether the Google sign-in file exists (never its contents).
    /// </summary>
    internal static AuthCheck AuthFromMarkers(string geminiDir, Func<string, bool> hasEnvironment)
    {
        if (hasEnvironment("GEMINI_API_KEY")) return new AuthCheck(AuthState.SignedIn, "", "Gemini API key from the environment");
        if (hasEnvironment("GOOGLE_GENAI_USE_VERTEXAI") || hasEnvironment("GOOGLE_GENAI_USE_GCA")) return new AuthCheck(AuthState.SignedIn, "", "Google Cloud from the environment");
        string? selected = null;
        try
        {
            var settings = Path.Combine(geminiDir, "settings.json");
            if (File.Exists(settings))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(settings), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var root = document.RootElement;
                selected = Str(root, "selectedAuthType")
                    ?? (Obj(root, "security") is { } security && Obj(security, "auth") is { } auth ? Str(auth, "selectedType") : null);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return AuthCheck.Unknown; }
        var googleSignIn = File.Exists(Path.Combine(geminiDir, "oauth_creds.json"));
        return selected switch
        {
            "oauth-personal" when googleSignIn => new AuthCheck(AuthState.SignedIn, "", "Google account"),
            "gemini-api-key" => new AuthCheck(AuthState.SignedOut, "Gemini CLI is set to use an API key, but GEMINI_API_KEY is not set."),
            null or "" => new AuthCheck(AuthState.SignedOut, "Gemini CLI has no sign-in method yet."),
            "vertex-ai" or "cloud-shell" => new AuthCheck(AuthState.Unknown, "Gemini CLI uses Google Cloud credentials, which T-Rex cannot check without a request."),
            _ when googleSignIn => new AuthCheck(AuthState.SignedIn, "", "Google account"),
            _ => new AuthCheck(AuthState.SignedOut, "Gemini CLI is not signed in."),
        };
    }

    internal static List<string> BuildArguments(AgentInvocation invocation)
    {
        // Full access (T-Rex's Full Access) uses Gemini CLI's documented yolo mode; otherwise auto_edit, and Gemini CLI's own command rules
        // apply. Only a switch the user turned off changes that: Run commands off never gets yolo, and project writes off gets Gemini CLI's
        // default mode, which cannot ask in a non-interactive run and so refuses edits and commands.
        // Least privilege below Full Access: a call that may not write gets Gemini CLI's default mode, which cannot pre-approve edits. Full Access
        // narrows nothing, because the user granted everything explicitly.
        var readOnly = !invocation.AllowWrites && invocation.NativeAccess != NativeAccessLevel.Full;
        var mode = invocation.WritesSwitchedOff || readOnly ? "default"
            : invocation.NativeAccess == NativeAccessLevel.Full && !invocation.CommandsSwitchedOff ? "yolo" : "auto_edit";
        var args = new List<string> { "--output-format", "json", "--approval-mode", mode };
        if (ModelName.IsValid(invocation.Model)) args.AddRange(["--model", invocation.Model!]);
        foreach (var folder in invocation.Skills.Select(skill => skill.Folder).Distinct()) args.AddRange(["--include-directories", folder]);
        foreach (var folder in AttachmentFolders(invocation)) args.AddRange(["--include-directories", folder]);
        return args;
    }

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Gemini CLI is not installed.", FallbackEligible = true };
        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Gemini CLI is working (it reports results when finished)"));
        var run = await Runner.RunAsync(new ProcessRequest
        {
            // Exempt from the allowlist on purpose: the agent CLI needs the user's own sign-in and provider variables (see ClaudeCodeAdapter).
            Environment = Platform.ChildEnvironment(),
            FileName = detection.Path,
            KeepOpenedWindows = invocation.AllowWrites,
            Arguments = BuildArguments(invocation),
            WorkingDirectory = invocation.WorkingDirectory,
            StdinText = WithSkills(invocation.Prompt, invocation.Skills),
            Timeout = invocation.Timeout,
            Label = $"Gemini CLI {invocation.Label}",
            OnStarted = handle => invocation.OnProcessStarted?.Invoke(handle.Pid),
        }, cancellationToken).ConfigureAwait(false);

        var (text, error, usage) = Parse(run.Stdout);
        if (run.Outcome == ProcessOutcome.Ok && text is { Length: > 0 })
        {
            ClearRejection(); RecordVerified(detection.Version);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = text.Trim(), Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration };
        }
        // Startup errors (for example "no auth method configured") arrive as a JSON document on stderr.
        error ??= Parse(run.Stderr).Error;
        if (IsUnsupportedClientFailure(run.Stdout + "\n" + run.Stderr + "\n" + error)) RecordRejection(detection.Version);
        return FailureFrom(run, error) with { Usage = usage };
    }

    // The provider's own refusal is the only evidence that a signed-in account cannot run this agent. It is kept
    // until the installed version changes, a run succeeds, or two weeks pass, so a stale refusal cannot stick forever.
    private string RejectionFile => Path.Combine(Platform.Paths.CacheRoot, "provider-status", "gemini-cli-rejected.json");

    private void RecordRejection(string? version)
    {
        ClearVerified();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RejectionFile)!);
            File.WriteAllText(RejectionFile, JsonSerializer.Serialize(new { version = version ?? "", at = DateTimeOffset.UtcNow }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void ClearRejection()
    {
        try { if (File.Exists(RejectionFile)) File.Delete(RejectionFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Non-empty when the provider refused this account on the installed version within the last two weeks.</summary>
    internal string RecentRejection(string? installedVersion)
    {
        try
        {
            if (!File.Exists(RejectionFile)) return "";
            using var document = JsonDocument.Parse(File.ReadAllText(RejectionFile));
            var version = document.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var at = document.RootElement.TryGetProperty("at", out var a) && a.TryGetDateTimeOffset(out var parsed) ? parsed : DateTimeOffset.MinValue;
            return version == (installedVersion ?? "") && DateTimeOffset.UtcNow - at < TimeSpan.FromDays(14)
                ? "Google refused this account for Gemini CLI (free personal tier is no longer supported for this client). Use Antigravity, or set GEMINI_API_KEY."
                : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    internal static (string? Text, string? Error, UsageReport? Usage) Parse(string stdout)
    {
        var start = stdout.IndexOf('{');
        if (start < 0) return (null, null, null);
        try
        {
            using var document = JsonDocument.Parse(stdout[start..]);
            var root = document.RootElement;
            var text = Str(root, "response");
            var error = Obj(root, "error") is { } e ? Str(e, "message") : null;
            UsageReport? usage = null;
            if (Obj(root, "stats") is { } stats && Obj(stats, "models") is { } models)
            {
                foreach (var model in models.EnumerateObject())
                {
                    if (Obj(model.Value, "tokens") is not { } tokens) continue;
                    usage = UsageReport.Combine(usage, new UsageReport { InputTokens = Num(tokens, "prompt"), OutputTokens = Num(tokens, "candidates"), CachedInputTokens = Num(tokens, "cached"), ReasoningTokens = Num(tokens, "thoughts"), Source = "Gemini CLI", RawMetadata = ProviderUsage.NumericMetadata(tokens) });
                }
            }
            return (text, error, usage);
        }
        catch (JsonException) { return (null, null, null); }
    }
}
