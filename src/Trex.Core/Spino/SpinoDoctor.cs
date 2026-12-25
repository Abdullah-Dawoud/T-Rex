using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;

namespace Trex.Core.Spino;

/// <summary>
/// Checks, step by step on this computer, everything a Spino request needs to control the computer: Spino's tools start and answer, the
/// app's relay (what every agent is started with) reaches them, OpenCode sees them, and which model Spino is set to. Each line says what
/// was found and the real error when a step fails. Nothing on the screen is changed: the only tool called is the one that reads it.
/// </summary>
public static class SpinoDoctor
{
    public static async Task<bool> RunAsync(TrexCore core, TextWriter output, string? relayExecutable, CancellationToken cancellationToken)
    {
        var ok = true;
        void Line(string text) { output.WriteLine(text); output.Flush(); }
        void Good(string text) => Line("OK      " + text);
        void Bad(string text) { ok = false; Line("PROBLEM " + text); }
        void Info(string text) => Line("        " + text);

        var started = DateTime.Now.AddSeconds(-1);
        Line("Spino check, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", " + Environment.OSVersion + (Environment.Is64BitProcess ? " 64-bit" : ""));
        Info("Spino model setting: " + (core.Settings.SpinoBrain.Length > 0 ? core.Settings.SpinoBrain : "(none chosen)")
            + " -> " + SpinoBrains.Resolve(core, core.Settings.SpinoBrain));

        // 1. Spino's tools (spino-tools in its own Python).
        var python = SpinoLocator.FindPython();
        if (python is null) { Bad("Spino's tools aren't installed: no Python with spino-tools was found. " + SpinoLocator.InstallHint); return false; }
        Good("Spino's tools are installed: " + python);
        await using var tools = new Looking(new McpSpinoTools(core.Platform, core.Runner, SpinoLocator.Spec(python, core.Settings.SpinoCountryCode, SpinoLocator.SourceFolder())));
        IReadOnlyList<McpToolDescription> listed;
        var clock = Stopwatch.StartNew();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            listed = await tools.ListToolsAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Bad("Spino's tools didn't start: " + Detail(ex));
            return false;
        }
        Good($"Spino's tools started in {clock.ElapsedMilliseconds} ms with {listed.Count} tools.");
        var missing = SpinoModel.Offered.Where(name => !SpinoModel.AppTools.Contains(name)
            && listed.All(tool => tool.Name != name)).ToList();
        if (missing.Count > 0) Bad("These tools are missing (an old copy of spino-tools?): " + string.Join(", ", missing));
        if (await CallAsync(tools, "screen_state", Info, Bad, cancellationToken).ConfigureAwait(false) is { } direct)
        {
            if (Failed(direct)) Bad("Spino's tools can't use this computer: screen_state -> " + Short(direct));
            else Good("Spino's tools answer: screen_state -> " + Short(direct));
        }

        // 2. The bridge every agent is started with, through the same relay program the app uses.
        SpinoBridge bridge;
        try
        {
            bridge = await SpinoBridge.ForAsync(tools, cancellationToken,
                relayExecutable is { Length: > 0 } relay ? spec => spec with { Command = relay, Arguments = [TrexControlBridge.RelayFlag] } : null).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Bad("The tools couldn't be shared with the agents: " + Detail(ex));
            return false;
        }
        Info("Agents start Spino's tools with: " + bridge.Spec.Command + " " + string.Join(" ", bridge.Spec.Arguments));
        if (!File.Exists(bridge.Spec.Command)) Bad("That program doesn't exist, so no agent can reach Spino's tools.");
        clock.Restart();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await using var session = await McpSession.OpenAsync(core.Platform, core.Runner, bridge.Spec, limit.Token).ConfigureAwait(false);
            Good($"An agent's view: Spino's tools reached through the app in {clock.ElapsedMilliseconds} ms ({session.Tools.Count} tools: "
                + string.Join(", ", session.Tools.Select(tool => tool.Name).Take(6)) + "…).");
            var raw = await session.CallAsync("screen_state", JsonSerializer.SerializeToElement(new { }), limit.Token).ConfigureAwait(false);
            var answered = SpinoReply.Payload(raw);
            if (Failed(answered)) Bad("An agent's call reached the tools, but they failed: screen_state -> " + Short(answered));
            else Good("An agent's call works: screen_state -> " + Short(answered));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException)
        {
            Bad("An agent can't reach Spino's tools through the app: " + Detail(ex));
        }

        // 2b. The same tools served by the app itself over HTTP, the way Codex, Claude Code and OpenCode reach them.
        if (bridge.HttpSpec is { } http)
        {
            Info("Agents that take an HTTP server reach Spino's tools at " + http.Url);
            clock.Restart();
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                await using var session = await McpSession.OpenAsync(core.Platform, core.Runner, http, limit.Token).ConfigureAwait(false);
                var raw = await session.CallAsync("screen_state", JsonSerializer.SerializeToElement(new { }), limit.Token).ConfigureAwait(false);
                var answered = SpinoReply.Payload(raw);
                if (Failed(answered)) Bad("Spino's tools over HTTP were reached, but they failed: screen_state -> " + Short(answered));
                else Good($"Spino's tools over HTTP: {session.Tools.Count} tools, a call answered in {clock.ElapsedMilliseconds} ms.");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
                Bad("Spino's tools over HTTP can't be reached: " + Detail(ex));
            }
        }
        else Bad("The app couldn't open a local port to serve Spino's tools over HTTP, so agents fall back to starting the app themselves.");

        // 3. OpenCode: is it there, and does it see Spino's tools?
        if (SpinoBrains.OpenCodePath(core) is { } openCode)
        {
            var version = await RunAsync(core.Runner, openCode, ["--version"], null, TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            Good("OpenCode: " + openCode + " (version " + version.Output.Trim() + ")");
            var major = SpinoBrains.OpenCodeMajor(core);
            if (major == 0) major = Trex.Core.Agents.OpenCodeAdapter.MajorVersion(version.Output) ?? 0;
            if (major >= 2)
            {
                // OpenCode 2's "mcp list" asks its background service, which never reads this check's settings (it keeps the ones it was
                // started with, and the state of a server that failed once). Spino runs OpenCode 2 on its own (--standalone), so that is
                // what is tried here: one short request with Spino's tools and the model T-Rex has for OpenCode.
                Info("OpenCode " + major + " lists servers from its background service, which Spino doesn't use: Spino runs OpenCode on its own with its tools.");
                var models = SpinoBrains.OpenCodeModels(core);
                var used = SpinoBrains.Resolve(core, core.Settings.SpinoBrain) is var setting && setting.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal) ? setting : SpinoBrains.Resolve(core, "");
                if ((models.FirstOrDefault(model => model.Value == used) ?? models.FirstOrDefault()) is { } choice)
                {
                    var model = choice.Value[SpinoBrains.OpenCode.Length..];
                    await using var alone = new SpinoOpenCode(openCode, Path.Combine(core.Platform.Paths.DataRoot, "spino-brain"), core.Log, major: major, runner: core.Runner)
                        { Tools = bridge.HttpOrRelay };
                    await ProbeAsync("OpenCode with " + model, (system, text, ct) => alone.AskAsync(model, system, text, ct), () => "", 90, alone).ConfigureAwait(false);
                }
                else Info("No OpenCode model is chosen in T-Rex, so no OpenCode request was tried.");
            }
            else
            {
            static bool Sees(string said) => said.Contains("spino", StringComparison.OrdinalIgnoreCase) && said.Contains("connected", StringComparison.OrdinalIgnoreCase)
                && !said.Contains("failed", StringComparison.OrdinalIgnoreCase);
            var listedServers = await RunAsync(core.Runner, openCode, ["mcp", "list"], SpinoOpenCode.Config(bridge.HttpOrRelay), TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
            var text = Clean(listedServers.Output + "\n" + listedServers.Errors);
            var how = bridge.HttpOrRelay.IsRemote ? " (over HTTP)" : "";
            var chosen = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
            var directRoute = chosen.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal) && SpinoOpenCodeDirect.Resolve(chosen[SpinoBrains.OpenCode.Length..]).Endpoint is not null;
            if (Sees(text)) Good("OpenCode sees Spino's tools" + how + ".");
            else if (directRoute) Info("OpenCode itself doesn't list Spino's tools" + how + " (" + Short(text, 200) + "); Spino's model doesn't need it, since Spino talks to its service directly.");
            else Bad("OpenCode doesn't see Spino's tools" + how + ". What OpenCode said: " + Short(text, 600));
            if (bridge.HttpOrRelay.IsRemote)
            {
                // For comparison only: OpenCode starting the app itself (the way agents without HTTP reach the tools).
                var selfStarted = await RunAsync(core.Runner, openCode, ["mcp", "list"], SpinoOpenCode.Config(bridge.Spec), TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
                var startedText = Clean(selfStarted.Output + "\n" + selfStarted.Errors);
                Info("OpenCode starting the app itself: " + (Sees(startedText) ? "works too." : Short(startedText, 300)));
            }
            }
        }
        else Info("OpenCode isn't installed (or T-Rex doesn't see it).");

        // 4. The model Spino is set to, for real: does it reach Spino's tools and call one? (One short request; it only reads the screen.)
        var brain = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
        Func<string, string, CancellationToken, Task<string>>? ask = null;
        SpinoOpenCode? ownOpenCode = null;
        var diagnostics = "";
        var timing = "";
        var warmUsed = false;
        if (brain.StartsWith(SpinoBrains.Agent, StringComparison.Ordinal))
        {
            var (id, model) = SpinoBrains.Split(brain[SpinoBrains.Agent.Length..]);
            if (core.Registry.Get(id) is { } adapter)
                ask = async (system, text, ct) =>
                {
                    // The agent run as Spino runs it, keeping what the agent printed about its tool servers for this report.
                    var folder = Path.Combine(core.Platform.Paths.DataRoot, "spino-brain");
                    Directory.CreateDirectory(folder);
                    var invocation = SpinoBrains.Invocation(folder, system, text, model,
                        SpinoBrains.ForAdapter(adapter, bridge.Spec, folder, Path.Combine(core.Platform.Paths.DataRoot, "spino-control")))
                        with { Effort = SpinoBrains.QuickEffort(core, adapter, model) };
                    // Where the time goes: the agent starting up, the model before its first tool, and the rest.
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    long session = -1, firstTool = -1;
                    invocation = invocation with
                    {
                        OnActivity = activity =>
                        {
                            if (session < 0 && activity.Kind == Trex.Core.Agents.ActivityKind.Status) session = watch.ElapsedMilliseconds;
                            if (firstTool < 0 && activity.Kind == Trex.Core.Agents.ActivityKind.ToolStarted) firstTool = watch.ElapsedMilliseconds;
                        },
                    };
                    var detection = core.Registry.DetectionForRun(id);
                    if (await SpinoBrains.KeptAsync(core, id, model, bridge.Spec, ct).ConfigureAwait(false) is { } kept)
                    {
                        warmUsed = true;
                        var answered = await kept.AskAsync(new SpinoAsk(system, [], text), ct).ConfigureAwait(false);
                        timing = $"{adapter.Name} kept running{(invocation.Effort is { } quick ? " (reasoning " + quick + ")" : "")}: finished at {watch.ElapsedMilliseconds} ms.";
                        return answered;
                    }
                    var result = await adapter.RunAsync(detection, invocation, ct).ConfigureAwait(false);
                    timing = $"{adapter.Name}{(invocation.Effort is { } effort ? " (reasoning " + effort + ")" : "")}: started in {session} ms, first tool at "
                        + $"{firstTool} ms, finished at {watch.ElapsedMilliseconds} ms.";
                    diagnostics = result.Diagnostics ?? "";
                    if (result.Outcome != RunOutcome.Ok) throw new InvalidOperationException(adapter.Name + ": " + result.Outcome + " " + Short(diagnostics, 300));
                    return result.Text;
                };
        }
        else if (brain.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal) && SpinoOpenCodeDirect.Resolve(brain[SpinoBrains.OpenCode.Length..]) is ({ } service, _))
        {
            // The way Spino answers a model from a service set up in OpenCode: straight to that service, with Spino's tools.
            Info($"Spino talks to {service.Name} directly ({new Uri(service.BaseUrl).Host}, model {service.Model}, "
                + (service.ApiKey is null ? "no key in OpenCode's settings, so none is sent" : "with the key from OpenCode's settings") + "), as OpenCode does.");
            clock.Restart();
            var native = await SpinoDirectThinker.CallsToolsAsync(service, cancellationToken, core.Log).ConfigureAwait(false);
            Info(native ? $"{service.Name} passes tools to the model (checked in {clock.ElapsedMilliseconds} ms): the model calls Spino's tools itself."
                : $"{service.Name} doesn't pass tools to the model (checked in {clock.ElapsedMilliseconds} ms): the model writes the steps and Spino runs them itself.");
            var model = new SpinoDirectThinker(tools, service, service.Name, core.Settings.SpinoTalkLanguage, core.Log);
            var calls = new List<string>();
            model.ToolFinished = run => { lock (calls) calls.Add(run.Name); };
            foreach (var (label, said) in new[] { ("hi", "hi"), ("screen", "Read what is on my screen now with your screen_state tool, then tell me in one short sentence which window is in front.") })
            {
                clock.Restart();
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    limit.CancelAfter(TimeSpan.FromSeconds(60));
                    var answer = await model.RunAsync(said, [], null, limit.Token).ConfigureAwait(false);
                    if (answer.Failed) Bad($"{service.Name} ({label}) failed after {clock.ElapsedMilliseconds} ms: " + Short(answer.Error, 300));
                    else Good($"{service.Name} ({label}) answered in {clock.ElapsedMilliseconds} ms" + (answer.FirstTokenMs >= 0 ? $" (first word at {answer.FirstTokenMs} ms)" : "")
                        + (answer.Tools.Count > 0 ? ", tools: " + string.Join(", ", answer.Tools.Select(t => t.Name)) : "")
                        + ": " + Short(answer.Reply, 160));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or TimeoutException or OperationCanceledException or JsonException)
                {
                    Bad($"{service.Name} ({label}) didn't answer within {clock.ElapsedMilliseconds} ms: " + Detail(ex));
                }
            }
            if (calls.Count == 0) Bad(service.Name + " didn't use Spino's tools when asked to read the screen.");
            // The same model through OpenCode itself, on this computer, for comparison.
            if (SpinoBrains.OpenCodePath(core) is { } plainOpenCode)
            {
                clock.Restart();
                var plain = await RunAsync(core.Runner, plainOpenCode, ["run", "--model", brain[SpinoBrains.OpenCode.Length..], "hi"], null, TimeSpan.FromSeconds(60), cancellationToken)
                    .ConfigureAwait(false);
                Info($"For comparison, OpenCode itself answered hi in {clock.ElapsedMilliseconds} ms: " + Short(Clean(plain.Output + " " + plain.Errors), 160));
            }
        }
        else if (brain.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal) && SpinoBrains.OpenCodePath(core) is { } path)
        {
            if (SpinoOpenCodeDirect.Resolve(brain[SpinoBrains.OpenCode.Length..]) is (null, { Length: > 0 } why)) Info("Through OpenCode itself, because " + why + ".");
            var model = brain[SpinoBrains.OpenCode.Length..];
            ownOpenCode = new SpinoOpenCode(path, Path.Combine(core.Platform.Paths.DataRoot, "spino-brain"), core.Log, major: SpinoBrains.OpenCodeMajor(core), runner: core.Runner)
            { Tools = bridge.HttpOrRelay };
            ask = (system, text, ct) => ownOpenCode.AskAsync(model, system, text, ct, SpinoBrains.AgentAsker(core, "opencode", model, bridge.Spec));
        }
        if (ask is null) Info("Spino's model is a direct connection to a provider: Spino gives it the tools itself.");
        else
        {
            try
            {
                await ProbeAsync(brain, ask, () => diagnostics, 150, ownOpenCode).ConfigureAwait(false);
                if (timing.Length > 0) Info("Timing: " + timing);
                if (warmUsed)
                {
                    // The same request again, now that Codex is already running: what every request after the first costs.
                    await ProbeAsync(brain + " (second request)", ask, () => diagnostics, 150, ownOpenCode).ConfigureAwait(false);
                    if (timing.Length > 0) Info("Timing: " + timing);
                }
            }
            finally { if (ownOpenCode is not null) await ownOpenCode.DisposeAsync().ConfigureAwait(false); }
        }

        // What the relays (the app started by an agent) and the app's HTTP address wrote during this check: who came, and how it went.
        try
        {
            if (File.Exists(TrexControlBridge.RelayLogPath))
                foreach (var line in File.ReadAllLines(TrexControlBridge.RelayLogPath).Where(line => DateTime.TryParseExact(line.Length >= 23 ? line[..23] : "", "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) && at >= started).TakeLast(20))
                    Info("tools log: " + line);
        }
        catch (IOException) { }

        // 6. T-Rex itself, apart from Spino: each agent of its team as a request would use it (its saved model, what it may still spend,
        // one short real question). Spino's changes must never stop T-Rex, and this says why it can't answer when it can't.
        Line("T-Rex (the main mode):");
        List<Trex.Core.Orchestration.TeamMember> members;
        try { members = core.BuildMembers(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { members = []; Bad("T-Rex couldn't list its agents: " + ex.Message); }
        if (members.Count == 0) Bad("T-Rex has no agent it can use (none installed, or none chosen for the team).");
        foreach (var member in members)
        {
            var name = member.Adapter.Name + (member.Model is { Length: > 0 } m ? " · " + m : " · its default model");
            if (member.ModelConfigurationProblem.Length > 0) { Bad($"T-Rex can't use {name}: {member.ModelConfigurationProblem}"); continue; }
            var allowed = Trex.Core.Orchestration.RoutingResolver.Resolve(core.Settings, null, member.Adapter.Id).Consumption;
            if (member.Adapter is IAccountUsageSource source)
            {
                try
                {
                    using var usageLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    usageLimit.CancelAfter(TimeSpan.FromSeconds(15));
                    var usage = await source.GetAccountUsageAsync(core.Registry.DetectionForRun(member.Adapter.Id), usageLimit.Token).ConfigureAwait(false);
                    var now = DateTimeOffset.UtcNow;
                    var current = usage.Windows.Where(window => window.ResetsAt is not { } reset || reset > now).ToList();
                    if (usage.Reported && current.Count > 0)
                    {
                        var used = current.Max(window => window.UsedPercent);
                        var windows = string.Join(", ", current.Select(window => $"{window.Label} {window.UsedPercent:0}%" + (window.ResetsAt is { } at ? " (resets " + at.ToLocalTime().ToString("ddd HH:mm") + ")" : "")));
                        // The person's own limit at work, not a fault.
                        if (used >= allowed) Line($"NOTE    {member.Adapter.Name} has used {used:0}% of its plan, and T-Rex is set to use it only up to {allowed}%, so T-Rex gives it no work: {windows}. Change the limit in Agents.");
                        else Info($"{member.Adapter.Name} plan use: {windows}; T-Rex may use it up to {allowed}%.");
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested || ex is IOException or InvalidOperationException or JsonException)
                { Info($"{member.Adapter.Name}: its plan use couldn't be read ({ex.GetType().Name})."); }
            }
            var folder = Path.Combine(core.Platform.Paths.DataRoot, "trex-check");
            Directory.CreateDirectory(folder);
            var question = new AgentInvocation
            {
                Prompt = "Reply with the single word OK.", WorkingDirectory = folder, Model = member.Model, Effort = member.Effort, Label = "check",
                AllowWrites = false, WritesSwitchedOff = true, AllowCommands = false, CommandsSwitchedOff = true, McpSwitchedOff = true,
                AllowNetwork = false, SubagentsEnabled = false, Timeout = TimeSpan.FromSeconds(90), Provider = member.Provider,
            };
            var watch = Stopwatch.StartNew();
            try
            {
                var result = await member.Adapter.RunAsync(core.Registry.DetectionForRun(member.Adapter.Id), question, cancellationToken).ConfigureAwait(false);
                if (result.Outcome == RunOutcome.Ok && result.Text.Trim().Length > 0)
                    Good($"T-Rex asked {name}: answered in {watch.ElapsedMilliseconds} ms ({Short(result.Text.Trim(), 60)}).");
                else
                    Bad($"T-Rex asked {name}: {result.Outcome} after {watch.ElapsedMilliseconds} ms. {result.FailureStage} {result.Reason} {Short(result.Diagnostics ?? "", 600)}".Trim());
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { Bad($"T-Rex asked {name}: it couldn't run ({ex.GetType().Name}: {Short(ex.Message, 300)})."); }
        }

        // 5. The agents T-Rex can use for Spino.
        foreach (var (id, name) in SpinoBrains.ReadyAgents(core)) Info("Agent ready for Spino: " + name + " (" + id + ")");
        Line(ok ? "Everything Spino needs to control the computer works." : "Send this whole text back: the PROBLEM lines say what's wrong.");
        return ok;

        // One short real request through a model with Spino's tools: did it reach them, and call one?
        async Task ProbeAsync(string label, Func<string, string, CancellationToken, Task<string>> probe, Func<string> said, int seconds, SpinoOpenCode? openCodeHere)
        {
            var calls = new List<string>();
            bridge.ToolFinished = run => { lock (calls) calls.Add(run.Name); };
            var connectionsBefore = bridge.Connections;
            clock.Restart();
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(seconds));
                var reply = await probe(SpinoModel.Instructions(DateTime.Now, core.Settings.SpinoTalkLanguage),
                    "Person: Read what is on my screen now with your screen_state tool, then tell me in one short sentence which window is in front.", limit.Token).ConfigureAwait(false);
                var connected = bridge.Connections > connectionsBefore || openCodeHere?.AnsweredWithTools == true;
                List<string> called;
                lock (calls) called = [.. calls];
                Info($"{label} answered in {clock.ElapsedMilliseconds} ms: " + Short(reply, 200));
                if (called.Count > 0) Good(label + " called Spino's tools: " + string.Join(", ", called));
                else if (!connected) Bad(label + " was started without reaching Spino's tools (it never connected to them).");
                else Bad(label + " connected to Spino's tools but didn't call any.");
                foreach (var line in said().Split('\n').Select(line => line.Trim())
                    .Where(line => line.Contains("mcp", StringComparison.OrdinalIgnoreCase) || line.Contains("tool", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("spino", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("approv", StringComparison.OrdinalIgnoreCase)).TakeLast(15))
                    Info("agent said: " + Short(line, 240));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException or HttpRequestException or JsonException)
            {
                Bad(label + " didn't answer: " + Detail(ex));
            }
            finally { bridge.ToolFinished = null; }
        }
    }

    private static async Task<JsonElement?> CallAsync(ISpinoTools tools, string name, Action<string> info, Action<string> bad, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            return await tools.CallAsync(name, new { }, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or OperationCanceledException)
        {
            bad("Spino's tools didn't answer " + name + ": " + Detail(ex));
            return null;
        }
    }

    private static async Task<(string Output, string Errors)> RunAsync(Trex.Core.Runtime.ProcessRunner runner, string executable, string[] arguments, string? config, TimeSpan limit, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath(),
        };
        SpinoOpenCode.Launch(start, executable, arguments, runner);
        if (config is not null) start.Environment["OPENCODE_CONFIG_CONTENT"] = config;
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("didn't start");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(limit);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } return ("", "(no answer within " + limit.TotalSeconds + " s)"); }
            return (await output.ConfigureAwait(false), await errors.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return ("", Detail(ex)); }
    }

    /// <summary>
    /// Spino's tools as a check may use them: they look, and nothing else. The model under test sometimes calls more than it was asked to, and
    /// a check must never press, type or open anything on the person's screen.
    /// </summary>
    private sealed class Looking(ISpinoTools tools) : ISpinoTools
    {
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken) => tool is "screen_state" or "window_controls" or "read_screen_text"
            ? tools.CallAsync(tool, arguments, cancellationToken)
            : Task.FromResult(JsonSerializer.SerializeToElement(new { ok = false, error = "This is only a check of Spino: nothing was done. Answer the question." }));
        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) => tools.ListToolsAsync(cancellationToken);
        public void Stop() => tools.Stop();
        public ValueTask DisposeAsync() => tools.DisposeAsync();
    }

    private static bool Failed(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty("ok", out var flag) && flag.ValueKind == JsonValueKind.False;

    /// <summary>Terminal colour codes out, so the text reads plainly.</summary>
    private static string Clean(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\x1B\[[0-9;]*[A-Za-z]", "").Trim();

    private static string Detail(Exception ex) => ex.GetType().Name + ": " + ex.Message + (ex.InnerException is { } inner ? " (" + inner.Message + ")" : "");

    private static string Short(JsonElement? value) => value is { } element ? Short(element.GetRawText(), 300) : "";

    private static string Short(string text, int length = 300)
    {
        text = text.Replace("\r", "").Replace("\n", " ");
        return text.Length <= length ? text : text[..length] + "…";
    }
}
