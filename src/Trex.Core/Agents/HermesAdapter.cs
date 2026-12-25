using System.Text;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>Hermes one-shot JSONL adapter. T-Rex owns connected tools and permission checks.</summary>
public sealed class HermesAdapter(ProcessRunner runner, IPlatformService platform) : CliAgentAdapter(runner, platform)
{
    public override string Id => "hermes";
    public override string Name => "Hermes";
    public override string Provider => "Nous Research (many providers)";
    public override string Description => "One-shot chat, planning and review through Hermes. Connected tools run through T-Rex.";
    public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
    {
        Capability.Planning, Capability.CodeReview, Capability.Debugging, Capability.Documents, Capability.Skills,
    };
    public override string DataDestination(string? model) => "The provider selected in Hermes";
    protected override string[] CommandNames => ["hermes"];
    public override ModelSettingsSupport ModelSettings { get; } = new()
    {
        Source = "hermes chat --help: --model and --format stream-json.",
    };

    public override AgentSetupInfo Setup { get; } = new()
    {
        Method = InstallMethod.Manual,
        OfficialUrl = "https://hermes-agent.nousresearch.com/docs/getting-started/quickstart/",
        ManualCommands = new Dictionary<OsKind, string>
        {
            [OsKind.Windows] = "Follow the official Hermes installation guide",
            [OsKind.MacOS] = "Follow the official Hermes installation guide",
            [OsKind.Linux] = "Follow the official Hermes installation guide",
        },
        WhatGetsInstalled = "Hermes Agent CLI.",
        SizeHint = "varies",
        AdminNote = "Install through Hermes' official instructions.",
        AccountNote = "Use Hermes setup to choose and sign in to a model provider. T-Rex never reads Hermes credentials.",
        LoginArguments = ["setup"],
        LoginInstructions = "A terminal opens with Hermes setup. Choose a provider and complete its sign-in.",
        LoginDocsUrl = "https://hermes-agent.nousresearch.com/docs/getting-started/quickstart/",
    };

    public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        if (detection.Path is null) return new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Hermes is not installed.", FallbackEligible = true };
        var answer = new StringBuilder();
        string? final = null;
        string? error = null;
        UsageReport? usage = null;
        var tools = new HermesToolTracker(invocation.OnActivity);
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
            Label = $"Hermes {invocation.Label}",
            OnStarted = handle => invocation.OnProcessStarted?.Invoke(handle.Pid),
            OnStdoutLine = line =>
            {
                if (TryParseJson(line) is not { } evt) return;
                switch (Str(evt, "type"))
                {
                    case "text" when Str(evt, "text") is { } chunk: tools.Continued(); answer.Append(chunk); break;
                    case "result":
                        tools.Continued();
                        final = Str(evt, "text");
                        error = Str(evt, "error");
                        if (Obj(evt, "tokens") is { } tokens)
                            usage = new UsageReport { InputTokens = Num(tokens, "input"), OutputTokens = Num(tokens, "output"), CachedInputTokens = Num(tokens, "cache_read"), Source = "Hermes", RawMetadata = ProviderUsage.NumericMetadata(tokens) };
                        break;
                    case "tool_use" when Str(evt, "name") is { } tool:
                        tools.Continued();
                        tools.Started(tool);
                        break;
                }
            },
        }, cancellationToken).ConfigureAwait(false);
        tools.Ended();
        var text = final ?? answer.ToString();
        if (run.Succeeded && !string.IsNullOrWhiteSpace(text))
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = text.Trim(), Usage = usage, CommandLine = run.CommandLine, Pid = run.Pid, ExitCode = run.ExitCode, Duration = run.Duration };
        return FailureFrom(run, error) with { Usage = usage };
    }

    /// <summary>
    /// Pairs each Hermes tool_use with a completion. Hermes's stream reports no result event per tool, so a tool counts as finished when
    /// Hermes continues with its next event (text, another tool or its result), and as ended when the run stops before that.
    /// </summary>
    internal sealed class HermesToolTracker(Action<AgentActivity>? emit)
    {
        private readonly List<(string Id, string Name)> _open = [];
        private int _count;

        public void Started(string tool)
        {
            string id;
            lock (_open) { id = "tool-" + ++_count; _open.Add((id, tool)); }
            emit?.Invoke(new AgentActivity(ActivityKind.ToolStarted, tool) { Id = id, NativeType = "tool_use", State = "Running" });
        }

        public void Continued() => Finish("Completed", "Hermes continued after this tool. Hermes does not report a tool's own result.");

        public void Ended() => Finish("Ended", "The run ended before Hermes reported anything after this tool.");

        private void Finish(string state, string detail)
        {
            (string Id, string Name)[] finished;
            lock (_open) { finished = [.. _open]; _open.Clear(); }
            foreach (var (id, name) in finished)
                emit?.Invoke(new AgentActivity(ActivityKind.ToolFinished, name) { Id = id, NativeType = "tool_use", State = state, Detail = detail });
        }
    }

    internal static IReadOnlyList<string> BuildArguments(AgentInvocation invocation)
    {
        var arguments = new List<string> { "chat", "--query-file", "-", "--oneshot", "--format", "stream-json", "--safe-mode", "--max-turns", "1" };
        if (ModelName.IsValid(invocation.Model)) arguments.AddRange(["--model", invocation.Model!]);
        return arguments;
    }
}
