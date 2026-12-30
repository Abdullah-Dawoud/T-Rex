using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>
/// Spino thinking with a model the person has in OpenCode (its free models included), through Spino's own OpenCode server: Spino's
/// prompt only, no OpenCode tools, no plan or build mode, no agent loop. The model answers with the Spino tools to call, as JSON, and
/// Spino runs them itself, so the model can never act outside what Spino's tools allow. One more round follows only when a tool's
/// answer has to be read (a window's buttons, a contact) or a tool failed.
/// </summary>
public sealed class SpinoOpenCodeThinker(ISpinoTools tools, string label, string model,
    Func<string, string, CancellationToken, Task<string>> asker, TrexLog? log = null, int askSeconds = 60) : ISpinoThinker
{
    /// <summary>Spino's own OpenCode server (or one OpenCode run per request when the server can't run).</summary>
    public SpinoOpenCodeThinker(ISpinoTools tools, SpinoOpenCode server, string model, TrexLog? log = null)
        : this(tools, "OpenCode · " + SpinoBrains.ShortModel(model), model, (system, text, ct) => server.AskAsync(model, system, text, ct), log) { }

    public const int MaxRounds = SpinoModel.MaxRounds;
    public const int MaxCalls = 12;
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private List<(string Name, string Arguments, string Description)>? _catalog;

    /// <summary>
    /// The most characters the model's service takes in one prompt (instructions and message together), or null for no limit. With a
    /// limit, the instructions, the tool list and the talk so far are made short enough to fit.
    /// </summary>
    public int? PromptLimit { get; set; }

    /// <summary>Told when the service refused a prompt as too long and named (or implied) its limit.</summary>
    public Action<int>? LimitFound { get; set; }

    public Action<string, JsonElement>? ToolStarting { get; set; }
    public Action<SpinoToolRun>? ToolFinished { get; set; }

    /// <summary>Test seam: answers in place of the model, given the system message and the person's message.</summary>
    public Func<string, string, CancellationToken, Task<string?>>? Ask { get; set; }

    /// <summary>The language the person speaks, from Spino's settings ("ar-en", "ar", "en", "fr"…).</summary>
    public string Language { get; set; } = "ar-en";

    public string Label { get; } = label;

    private readonly SpinoSteering _steering = new();

    public bool Steer(string words) => _steering.Add(words);

    public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        _steering.Open();
        try { return await RunOpenAsync(said, history, speak, cancellationToken).ConfigureAwait(false); }
        finally { _steering.Close(); }
    }

    private async Task<SpinoModelResult> RunOpenAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        long firstToken = -1, firstAction = -1;
        var runs = new List<SpinoToolRun>();
        var reply = "";
        var handoff = "";
        _catalog ??= await CatalogAsync(cancellationToken).ConfigureAwait(false);
        var results = new StringBuilder();
        var lastSay = "";
        bool retried = false, fixing = false, shrunk = false;
        for (var round = 0; round < MaxRounds; round++)
        {
            string? text;
            var (system, message) = Prompt(history, said, results.ToString());
            try { text = await (Ask ?? AskServerAsync)(system, message, cancellationToken).ConfigureAwait(false); }
            catch (SpinoPromptTooLongException tooLong) when (!shrunk)
            {
                // The service takes less than was sent: the prompt is made to fit its limit and asked again at once.
                shrunk = true;
                PromptLimit = tooLong.Limit ?? (system.Length + message.Length) * 2 / 3;
                LimitFound?.Invoke(PromptLimit.Value);
                round--;
                continue;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
            {
                log?.Error("spino_opencode_failed", ex, new { model });
                return new SpinoModelResult(reply, runs, firstToken, firstAction, clock.ElapsedMilliseconds, handoff, runs.Count == 0, ex.Message);
            }
            if (firstToken < 0) firstToken = clock.ElapsedMilliseconds;
            // A first answer in plain words isn't the JSON asked for either: a model that wasn't told (or forgot) that it works this
            // computer answers "I can't see your screen" in words, and that is never passed on as the answer.
            var plain = text is not null && !text.Contains('{');
            if ((plain && round == 0 && !retried ? null : Parse(text)) is not { } answer)
            {
                // A reply that isn't the JSON asked for: once, the model is told so and answers again.
                if (round == 0 && !retried)
                {
                    retried = true;
                    results.AppendLine("(Your last answer wasn't the JSON asked for. You do work this computer: every action listed above runs on it as soon as " +
                        "you name it, and its result comes back to you. Never say you can't see, read or use it; take the step. Answer with only the JSON.)");
                    round--;
                    continue;
                }
                return new SpinoModelResult(reply, runs, firstToken, firstAction, clock.ElapsedMilliseconds, handoff, runs.Count == 0, "The model gave no usable answer.");
            }
            // Only the words of the last round are said: a round that still works is never narrated.
            if (answer.Say.Length > 0) lastSay = answer.Say;
            if (answer.Handoff.Length > 0) handoff = answer.Handoff;
            var acted = false;
            var failed = false;
            foreach (var (tool, arguments) in answer.Calls)
            {
                // The person said something: the rest of these steps wait until the model has heard it.
                if (_steering.Waiting) { results.Append(tool).AppendLine(" -> not run yet: the person said something, see below. Name it again if it still fits."); continue; }
                if (firstAction < 0) firstAction = clock.ElapsedMilliseconds;
                var run = await CallAsync(tool, arguments, clock, cancellationToken).ConfigureAwait(false);
                runs.Add(run);
                results.Append(tool).Append(' ').Append(JsonSerializer.Serialize(run.Arguments, Readable)).Append(" -> ")
                    .AppendLine(Shorten(run.Result.GetRawText(), 1500));
                if (!SpinoModel.LookTools.Contains(tool)) acted = true;
                if (run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                    failed = true;
            }
            // Finished when the model says so, or when it asked for nothing more to do. A step that failed gets one more round, so the
            // model can fix it (or say what failed) instead of claiming it was done.
            // What the person said meanwhile is told with the results, and gets a round of its own when nothing else is left.
            if ((answer.Calls.Count == 0 || answer.Done && !(failed && !fixing) ? _steering.TakeOrClose() : _steering.Take()) is { } more)
            {
                lastSay = "";
                results.Append("The person just said: ").AppendLine(JsonSerializer.Serialize(more, Readable)).Append('(').Append(SpinoSteering.Meaning).AppendLine(")");
            }
            else if (answer.Calls.Count == 0) break;
            else if (answer.Done && !(failed && !fixing)) break;
            if (answer.Done && failed && !fixing) { fixing = true; lastSay = ""; results.AppendLine("(A step failed: fix it, or say what failed.)"); }
            // After acting, the model sees the screen as it is now before its next step.
            if (acted)
            {
                try
                {
                    var look = await tools.CallAsync("screen_state", new { controls = 25 }, cancellationToken).ConfigureAwait(false);
                    results.Append("screen now -> ").AppendLine(Shorten(look.GetRawText(), 2500));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { }
            }
        }
        reply = lastSay;
        if (reply.Length == 0 && runs.Count > 0)
            reply = await SayAsync(said, string.Join("; ", runs.Select(run => run.Name + " -> " + Shorten(run.Result.GetRawText(), 300))), history, cancellationToken)
                .ConfigureAwait(false) ?? "";
        if (reply.Length > 0) speak?.Invoke(reply);
        return new SpinoModelResult(reply, runs, firstToken, firstAction, clock.ElapsedMilliseconds, handoff, false, "");
    }

    public async Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken)
    {
        const string format = """Answer with only this JSON and nothing else: {"say": "<your words>"}""";
        var system = (PromptLimit is null ? SpinoModel.Instructions(DateTime.Now, Language) : SpinoModel.ShortInstructions(DateTime.Now, Language)) + "\n\n" + format;
        var message = PromptLimit is { } limit ? FitMessage(history, ISpinoThinker.DoneMessage(said, done), "", limit - 300 - system.Length)
            : Message(history, ISpinoThinker.DoneMessage(said, done), "");
        try
        {
            var text = await (Ask ?? AskServerAsync)(system, message, cancellationToken).ConfigureAwait(false);
            return Parse(text) is { Say.Length: > 0 } answer ? answer.Say : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
        {
            log?.Error("spino_say_failed", ex, new { model });
            return null;
        }
    }

    private async Task<string?> AskServerAsync(string system, string text, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(askSeconds));
        try { return await asker(system, text, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException("The model took longer than " + askSeconds + " seconds to answer."); }
    }

    private async Task<SpinoToolRun> CallAsync(string tool, JsonElement arguments, Stopwatch clock, CancellationToken cancellationToken)
    {
        var at = clock.ElapsedMilliseconds;
        JsonElement result;
        if (!SpinoModel.Offered.Contains(tool))
            result = JsonSerializer.SerializeToElement(new { ok = false, error = $"There is no tool called {tool}." });
        else
        {
            ToolStarting?.Invoke(tool, arguments);
            try { result = SpinoPicture.Without(await tools.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false)); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
            { result = JsonSerializer.SerializeToElement(new { ok = false, error = "Spino's tools didn't answer: " + ex.Message }); }
        }
        var run = new SpinoToolRun(tool, arguments, result, at);
        ToolFinished?.Invoke(run);
        return run;
    }

    /// <summary>The tools on offer, one line each: name, what it does, and its arguments with their types.</summary>
    private async Task<List<(string Name, string Arguments, string Description)>> CatalogAsync(CancellationToken cancellationToken)
    {
        var listed = await tools.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<(string, string, string)>();
        foreach (var tool in listed.Where(tool => SpinoModel.Offered.Contains(tool.Name) && tool.Name != SpinoModel.PictureTool && !tool.DeclaresDestructive))
        {
            var arguments = "";
            try
            {
                if (JsonNode.Parse(string.IsNullOrWhiteSpace(tool.InputSchema) ? "{}" : tool.InputSchema) is JsonObject schema
                    && schema["properties"] is JsonObject properties)
                    arguments = string.Join(", ", properties.Select(pair => pair.Key + ":" + (pair.Value?["type"]?.ToString() ?? "any")));
            }
            catch (JsonException) { }
            entries.Add((tool.Name, arguments, OneLine(tool.Description)));
        }
        return entries;
    }

    /// <summary>The tools, one line each, with descriptions cut to <paramref name="width"/> characters (0: name and arguments only).</summary>
    public static string Catalog(IEnumerable<(string Name, string Arguments, string Description)> entries, int width)
    {
        var lines = new StringBuilder();
        foreach (var (name, arguments, description) in entries)
        {
            lines.Append("- ").Append(name).Append('(').Append(arguments).Append(')');
            if (width > 0 && description.Length > 0) lines.Append(": ").Append(Shorten(description, width));
            lines.AppendLine();
        }
        return lines.ToString();
    }

    /// <summary>
    /// This round's instructions and message. Without a limit they are the full ones; with one, the full instructions if they fit, else
    /// the short ones with the tool descriptions cut until they fit, and the message keeps the latest of the talk and the results.
    /// </summary>
    private (string System, string Message) Prompt(IReadOnlyList<SpinoChatLine> history, string said, string results)
    {
        var now = DateTime.Now;
        var entries = _catalog ?? [];
        if (PromptLimit is not { } limit) return (SystemMessage(Catalog(entries, 220), now, Language), Message(history, said, results));
        var budget = limit - 300;
        var message = FitMessage(history, said, results, budget / 2);
        var room = budget - message.Length;
        var full = SystemMessage(Catalog(entries, 220), now, Language);
        if (full.Length <= room) return (full, message);
        var system = "";
        foreach (var width in new[] { 160, 100, 60, 30, 0 })
        {
            system = SystemMessage(Catalog(entries, width), now, Language, brief: true);
            if (system.Length <= room) break;
        }
        // The shortest instructions still too long for half the room: the message gives up what it must (its older part).
        if (system.Length > room) message = FitMessage(history, said, results, Math.Max(400, budget - system.Length));
        return (system, message);
    }

    /// <summary>The message cut to <paramref name="room"/> characters: fewer, shorter past lines, then only the latest results.</summary>
    public static string FitMessage(IReadOnlyList<SpinoChatLine> history, string said, string results, int room)
    {
        var whole = Message(history, said, results);
        if (whole.Length <= room) return whole;
        var recent = history.Where(line => !line.Background).TakeLast(2).Select(line => line with { Text = Shorten(OneLine(line.Text), 200) }).ToList();
        var left = Math.Max(0, room - Message(recent, said, "").Length - 120);
        var kept = results.Length <= left ? results : left == 0 ? "" : "…" + results[^left..];
        // As much of the chat's folder as still fits.
        var background = SpinoChatLine.BackgroundOf(history);
        if (background.Length > 0 && left - kept.Length is > 300 and var free) recent.Insert(0, new SpinoChatLine(false, Shorten(background, free - 1), Background: true));
        return Message(recent, said, kept);
    }

    public static string SystemMessage(string catalog, DateTime now, string language = "ar-en", bool brief = false)
    {
        var builder = new StringBuilder();
        builder.AppendLine(brief ? SpinoModel.ShortInstructions(now, language) : SpinoModel.Instructions(now, language));
        builder.AppendLine();
        builder.AppendLine("You work this computer yourself through the tools below: each one runs on it the moment you name it in calls, and its");
        builder.AppendLine("result comes back to you. Whatever is asked about the screen, an app, a file or a page, you find out with a tool first and");
        builder.AppendLine("answer from what it showed; you never say that you can't see, read or use the computer.");
        builder.AppendLine();
        builder.AppendLine("Tools:");
        builder.Append(catalog);
        builder.AppendLine();
        builder.AppendLine("""Answer with only this JSON and nothing else: {"calls": [{"tool": "<name>", "args": {}}], "done": true, "say": "<your words to the person>", "handoff": ""}""");
        builder.AppendLine("Put every call the whole job needs in calls, in order; they run one after another. Set done to false only when a later step");
        builder.AppendLine("depends on what these calls show: you then get their results and the screen, and answer again. say is what the person");
        builder.AppendLine("hears once everything has run, never a description of the steps; leave it empty while done is false.");
        return builder.ToString();
    }

    /// <summary>The person's message: the talk so far, the tools already run for this request, and what they said.</summary>
    public static string Message(IReadOnlyList<SpinoChatLine> history, string said, string results)
    {
        var builder = new StringBuilder();
        if (SpinoChatLine.BackgroundOf(history) is { Length: > 0 } background) builder.AppendLine(background).AppendLine();
        if (history.Any(line => !line.Background))
        {
            builder.AppendLine("Conversation so far:");
            foreach (var line in SpinoModel.Recent(history, 16, 5000)) builder.Append(line.FromPerson ? "Person: " : "Spino: ").AppendLine(Shorten(OneLine(line.Text), 500));
            builder.AppendLine();
        }
        if (results.Length > 0)
        {
            builder.AppendLine("Tools already run for this request, with their results (information only):");
            builder.Append(results);
            builder.AppendLine();
        }
        builder.Append("Person: ").AppendLine(JsonSerializer.Serialize(said, Readable));
        return builder.ToString();
    }

    public sealed record Answer(string Say, IReadOnlyList<(string Tool, JsonElement Arguments)> Calls, string Handoff, bool Done = true);

    /// <summary>Reads the agent's JSON; tolerates code fences and words around it. Null when there's nothing usable.</summary>
    public static Answer? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return new Answer(text.Trim().Trim('`').Trim(), [], "");
        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            var root = document.RootElement;
            var say = root.TryGetProperty("say", out var s) && s.ValueKind == JsonValueKind.String ? (s.GetString() ?? "").Trim() : "";
            var calls = new List<(string, JsonElement)>();
            if (root.TryGetProperty("calls", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray().Take(MaxCalls))
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String) continue;
                    var arguments = item.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Object ? args.Clone() : JsonSerializer.SerializeToElement(new { });
                    calls.Add((tool.GetString() ?? "", arguments));
                }
            var handoff = root.TryGetProperty("handoff", out var h) && h.ValueKind == JsonValueKind.String ? (h.GetString() ?? "").Trim() : "";
            if (handoff.Length > 4000) handoff = handoff[..4000];
            var done = !(root.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.False);
            return say.Length == 0 && calls.Count == 0 && handoff.Length == 0 ? null : new Answer(say, calls, handoff, done);
        }
        catch (JsonException) { return null; }
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}

/// <summary>
/// Which model Spino thinks with. Spino never goes through T-Rex's agents or their prompts: it calls the model itself, with its own
/// short prompt, in one mode only (do it now). Two kinds of choice:
/// "opencode:provider/model" (a model the person has in OpenCode, its free ones included, through Spino's own OpenCode server) and
/// "api:provider|model" (a provider called directly with its key, or a model running on this computer).
/// </summary>
public static class SpinoBrains
{
    public const string OpenCode = "opencode:";
    public const string Api = "api:";
    /// <summary>A T-Rex agent with one of its models: "agent:codex|gpt-5.4-mini". Spino gives it only its own short instructions.</summary>
    public const string Agent = "agent:";

    /// <summary>One model on offer: what the setting stores, the group it is listed under, and its name.</summary>
    public sealed record Choice(string Value, string Source, string Label);

    /// <summary>Where OpenCode is installed (as T-Rex found it), or null when it isn't on this computer.</summary>
    public static string? OpenCodePath(TrexCore core)
    {
        if (core.Registry.Get("opencode") is null) return null;
        var detection = core.Registry.DetectionForRun("opencode");
        if (detection.Status is AgentStatus.NotInstalled or AgentStatus.PlatformUnsupported) return null;
        return detection.Path is { Length: > 0 } path && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The T-Rex agents that can answer now (installed, signed in, healthy), OpenCode left out because it has its own faster route.
    /// Each with its display name.
    /// </summary>
    public static IReadOnlyList<(string Id, string Name)> ReadyAgents(TrexCore core)
    {
        var list = new List<(string, string)>();
        foreach (var adapter in core.Registry.Adapters)
        {
            if (adapter.Id.Equals("opencode", StringComparison.OrdinalIgnoreCase) || !Enabled(core, adapter.Id)) continue;
            var detection = core.Registry.DetectionForRun(adapter.Id);
            if (detection.Status is not (AgentStatus.Supported or AgentStatus.Available)) continue;
            list.Add((adapter.Id, adapter.Name));
        }
        return list;
    }

    /// <summary>True when the person turned the agent on in T-Rex (every agent counts while none is turned on yet).</summary>
    public static bool Enabled(TrexCore core, string id) =>
        core.Settings.EnabledAgents.Count == 0 || core.Settings.EnabledAgents.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>An agent's models from T-Rex's list of them, the one chosen in T-Rex first; just "its default" when T-Rex has none listed.</summary>
    public static IReadOnlyList<Choice> AgentModels(TrexCore core, string id)
    {
        var name = core.Registry.Get(id)?.Name ?? id;
        var chosen = core.Settings.AgentOptions.GetValueOrDefault(id)?.Model;
        var list = new List<Choice>();
        if (!string.IsNullOrEmpty(chosen)) list.Add(new Choice(Agent + id + "|" + chosen, name, chosen));
        foreach (var model in core.Models.Cached(id)?.Models ?? [])
            if (!string.Equals(model.Id, chosen, StringComparison.Ordinal))
                list.Add(new Choice(Agent + id + "|" + model.Id, name, string.IsNullOrWhiteSpace(model.DisplayName) ? model.Id : model.DisplayName));
        if (list.Count == 0) list.Add(new Choice(Agent + id + "|", name, name + "'s default model"));
        return list;
    }

    /// <summary>Asks a T-Rex agent once, with no tools, no files and no commands: Spino's instructions and the message are the whole prompt.</summary>
    /// <summary>
    /// Runs a T-Rex agent once with Spino's instructions and the message as the whole prompt, and Spino's tools (<paramref name="tools"/>,
    /// the "spino" MCP server) as its only tools: no files, no commands, no T-Rex prompts, modes or teams. The agent acts in its own loop
    /// and the text it ends with comes back.
    /// </summary>
    public static Func<string, string, CancellationToken, Task<string>> AgentAsker(TrexCore core, string id, string model, McpServerSpec? tools = null) => async (system, text, cancellationToken) =>
    {
        if (core.Registry.Get(id) is not { } adapter) throw new InvalidOperationException("The model failed: " + id + " isn't in T-Rex anymore.");
        var detection = core.Registry.DetectionForRun(id);
        var folder = Path.Combine(core.Platform.Paths.DataRoot, "spino-brain");
        Directory.CreateDirectory(folder);
        var invocation = Invocation(folder, system, text, model, ForAdapter(adapter, tools, folder, Path.Combine(core.Platform.Paths.DataRoot, "spino-control")))
            with { Effort = QuickEffort(core, adapter, model) };
        // Claude Code, Codex and OpenCode start Spino's tools themselves; any other agent gets them the way T-Rex gives tools to an agent
        // without its own MCP support (T-Rex runs each call it asks for and hands back the result).
        var result = tools is null || CarriesToolsItself(adapter)
            ? await adapter.RunAsync(detection, invocation, cancellationToken).ConfigureAwait(false)
            : await new Trex.Core.Connections.AgentCapabilityGateway(core.McpProbe).RunAsync(adapter, detection, invocation, cancellationToken).ConfigureAwait(false);
        // An agent that did its steps and ended without a word did not fail: the thinker words the reply from what was done.
        if (result.Outcome == RunOutcome.Ok && (tools is not null || result.Text.Trim().Length > 0)) return result.Text;
        var why = result.Outcome switch
        {
            RunOutcome.AuthRequired => adapter.Name + " needs you to sign in again.",
            RunOutcome.TimedOut => adapter.Name + " took too long.",
            RunOutcome.StartFailed => adapter.Name + " didn't start.",
            RunOutcome.Unavailable => adapter.Name + " isn't available right now" + (result.Failure?.Code is { Length: > 0 } code ? " (" + code + ")." : "."),
            _ => result.Diagnostics.Trim() is { Length: > 0 } detail ? adapter.Name + ": " + (detail.Length > 240 ? detail[..240] + "…" : detail)
                : adapter.Name + " gave no answer.",
        };
        throw new InvalidOperationException("The model failed: " + why);
    };

    /// <summary>
    /// One Spino request for an agent: Spino's instructions and the person's words, Spino's tools as its only tools (MCP switched to just
    /// that server), and no project writes or commands.
    /// </summary>
    internal static AgentInvocation Invocation(string folder, string system, string text, string model, McpServerSpec? tools) => new()
    {
        Prompt = system + "\n\n" + text, WorkingDirectory = folder, Model = model.Length > 0 ? model : null, Label = "Spino",
        AllowWrites = false, WritesSwitchedOff = true, AllowCommands = false, CommandsSwitchedOff = true, McpSwitchedOff = true,
        McpServers = tools is null ? [] : [tools], ApproveSensitiveTool = (_, _) => Task.FromResult(true), OnlySuppliedTools = tools is not null,
        AllowNetwork = false, SubagentsEnabled = false, Timeout = TimeSpan.FromMinutes(20),   // a long job may run; Spino's own watch ends a silent one
    };

    /// <summary>
    /// Spino's tools as <paramref name="adapter"/> takes them. T-Rex's OpenCode route reads its servers from a settings file in T-Rex's own
    /// folder (the token in a file beside it): without that file OpenCode got no tools at all, and with nothing to carry it fell back to its
    /// read-only "plan" agent, which only writes plans.
    /// </summary>
    internal static McpServerSpec? ForAdapter(IAgentAdapter adapter, McpServerSpec? tools, string folder, string tokenFolder)
    {
        // Spino's own tools go to an agent that takes an HTTP server as the app's HTTP server (SpinoBridge.SpecFor).
        if (tools is not null && tools.Name == SpinoBridge.ServerName && SpinoBridge.Shared is { } bridge && ReferenceEquals(tools, bridge.Spec))
            tools = bridge.SpecFor(adapter);
        if (tools is null || adapter is not OpenCodeAdapter) return tools;
        return Trex.Core.Connections.ControlBridgeConfig.OpenCodeConfig(folder, tools, tokenFolder) is { } file ? tools with { ConfigFile = file } : tools;
    }

    /// <summary>The agents kept running, the one used last at the end: the chosen model and, when there is one, its backup.</summary>
    private static readonly List<(string Key, ISpinoSession Session)> Kept = [];
    private const int MostKept = 2;
    private static readonly SemaphoreSlim KeptGate = new(1, 1);

    /// <summary>
    /// The agent kept running between Spino's requests (Claude Code or Codex), or null when it can't be: the caller then runs it once per
    /// request. Two are kept at most; another model, or Spino's tools started again, replaces the one used longest ago.
    /// </summary>
    internal static async Task<ISpinoSession?> KeptAsync(TrexCore core, string id, string model, McpServerSpec tools, CancellationToken cancellationToken)
    {
        if (!core.Settings.SpinoWarmAgent || core.Registry.Get(id) is not { } adapter || adapter is not (CodexAdapter or ClaudeCodeAdapter or OpenCodeAdapter)) return null;
        // OpenCode's private server has OpenCode's own models; a provider the person set up is reached another way.
        if (adapter is OpenCodeAdapter && !model.StartsWith("opencode/", StringComparison.Ordinal)) return null;
        if (core.Registry.DetectionForRun(id).Path is not { Length: > 0 } executable) return null;
        var folder = Path.Combine(core.Platform.Paths.DataRoot, "spino-brain");
        var invocation = Invocation(folder, "", "", model, ForAdapter(adapter, tools, folder, Path.Combine(core.Platform.Paths.DataRoot, "spino-control")));
        var effort = QuickEffort(core, adapter, model);
        await KeptGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string key;
            Func<ISpinoSession> make;
            if (adapter is ClaudeCodeAdapter claude)
            {
                var (arguments, environment) = claude.WarmSetup(invocation with { Effort = effort });
                key = string.Join("\n", [executable, .. arguments("")]);
                make = () => new SpinoClaudeWarm(executable, arguments, environment, folder, core.Runner, model);
            }
            else if (adapter is OpenCodeAdapter)
            {
                var served = SpinoBridge.Shared?.HttpOrRelay ?? tools;
                key = string.Join("\n", [executable, model, effort ?? "", served.Url, served.Command, .. served.Arguments]);
                make = () => new SpinoOpenCodeWarm(executable, folder, model, served, core.Log, core.Runner, effort);
            }
            else
            {
                var (overrides, environment) = ((CodexAdapter)adapter).AppServerSetup(executable, invocation);
                key = string.Join("\n", [executable, model, effort ?? "", .. overrides]);
                make = () => new SpinoCodexWarm(executable, overrides, environment, folder, core.Runner, model, effort);
            }
            var at = Kept.FindIndex(kept => kept.Key == key);
            if (at >= 0)
            {
                var running = Kept[at];
                Kept.RemoveAt(at);
                Kept.Add(running);
                return running.Session.Unusable ? null : running.Session;
            }
            while (Kept.Count >= MostKept)
            {
                await Kept[0].Session.DisposeAsync().ConfigureAwait(false);
                Kept.RemoveAt(0);
            }
            var made = make();
            Kept.Add((key, made));
            return made;
        }
        finally { KeptGate.Release(); }
    }

    /// <summary>Ends the kept agents (T-Rex is closing, or Spino was turned off).</summary>
    public static async Task ReleaseAsync()
    {
        await KeptGate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (_, session) in Kept) await session.DisposeAsync().ConfigureAwait(false);
            Kept.Clear();
        }
        finally { KeptGate.Release(); }
    }

    /// <summary>
    /// Spino's requests are short computer steps, where a model's long hidden reasoning is mostly waiting: a model that offers a low
    /// reasoning setting gets it (the model's own catalog says which settings it has; null keeps the model's default).
    /// </summary>
    internal static string? QuickEffort(TrexCore core, IAgentAdapter adapter, string model)
    {
        if (model.Length == 0 || adapter is not (CodexAdapter or ClaudeCodeAdapter or OpenCodeAdapter)) return null;
        var offered = ModelSelection.Find(core.Models.Cached(adapter.Id)?.Models ?? [], model)?.Efforts ?? [];
        // OpenCode names each model's own settings (variants); the others have one fixed set.
        return new[] { "low", "minimal" }.FirstOrDefault(effort => offered.Contains(effort, StringComparer.Ordinal)
            && (adapter is OpenCodeAdapter || adapter.ModelSettings.ReasoningEfforts.Contains(effort, StringComparer.Ordinal)));
    }

    /// <summary>Whether the agent is started with MCP servers itself (rather than through T-Rex's tool gateway).</summary>
    internal static bool CarriesToolsItself(IAgentAdapter adapter) => adapter.Capabilities.Contains(Capability.Mcp) || adapter is OpenCodeAdapter;

    /// <summary>OpenCode's major version as T-Rex detected it (0 when it can't tell: Spino then asks OpenCode).</summary>
    public static int OpenCodeMajor(TrexCore core) =>
        core.Registry.Get("opencode") is null ? 0 : OpenCodeAdapter.MajorVersion(core.Registry.DetectionForRun("opencode").Version ?? "") ?? 0;

    /// <summary>The models the person has in OpenCode, from T-Rex's list of them, with the one chosen in T-Rex first.</summary>
    public static IReadOnlyList<Choice> OpenCodeModels(TrexCore core)
    {
        var list = new List<Choice>();
        var chosen = core.Settings.AgentOptions.GetValueOrDefault("opencode")?.Model;
        if (chosen is { Length: > 0 }) list.Add(new Choice(OpenCode + chosen, "OpenCode", Friendly(chosen)));
        foreach (var info in core.Models.Cached("opencode")?.Models ?? [])
        {
            if (info.Id.Length == 0 || list.Any(choice => choice.Value == OpenCode + info.Id)) continue;
            list.Add(new Choice(OpenCode + info.Id, "OpenCode", info.DisplayName.Length > 0 ? info.DisplayName : Friendly(info.Id)));
        }
        return list;
    }

    /// <summary>The providers Spino can call directly: the ones with a key saved, and the ones that run on this computer.</summary>
    public static IReadOnlyList<SpinoProvider> DirectProviders(TrexCore core) =>
        SpinoProviders.All(core.Settings.Providers).Where(provider => !provider.NeedsKey || SpinoProviders.Key(core.Platform, provider.Id) is not null).ToList();

    /// <summary>
    /// What Spino uses when nothing usable is chosen: the first provider with a key, else the model chosen for OpenCode in T-Rex, else
    /// the quickest free OpenCode model, else an agent that is ready, and a model on this computer last. An older "trex" setting becomes one of these.
    /// </summary>
    public static string Resolve(TrexCore core, string setting)
    {
        // A model the person picked stays picked: Spino never switches to another one behind their back. If it can't be reached,
        // the reply says why.
        if (setting.StartsWith(OpenCode, StringComparison.Ordinal) && setting.Length > OpenCode.Length) return setting;
        if (setting.StartsWith(Api, StringComparison.Ordinal) && setting.Length > Api.Length) return setting;
        if (setting.StartsWith(Agent + "opencode|", StringComparison.OrdinalIgnoreCase) && setting.Length > Agent.Length + 9)
            return OpenCode + setting[(Agent.Length + 9)..];   // OpenCode always takes its own fast route
        if (setting.StartsWith(Agent, StringComparison.Ordinal) && setting.Length > Agent.Length
            && !setting.StartsWith(Agent + "opencode", StringComparison.OrdinalIgnoreCase)) return setting;
        // Nothing picked: a provider with a key comes first. It is called directly with native tool calls and streaming (the fastest
        // and surest way to get things done by voice); OpenCode's models answer through its server, which is slower.
        if (DirectProviders(core).FirstOrDefault(p => p.ChatModel.Length > 0 && p.NeedsKey) is { } keyed) return Api + keyed.Id + "|" + keyed.ChatModel;
        var openCode = OpenCodePath(core) is not null;
        if (openCode && core.Settings.AgentOptions.GetValueOrDefault("opencode")?.Model is { Length: > 0 } chosen) return OpenCode + chosen;
        var models = openCode ? core.Models.Cached("opencode")?.Models.Where(model => model.Id.Length > 0).ToList() ?? [] : [];
        // A small model on this computer often can't call tools at all, and answers in half a minute where a free one online takes seconds.
        if (models.Where(model => model.Location != PrivacyKind.Local).OrderByDescending(Quick).FirstOrDefault() is { } online) return OpenCode + online.Id;
        if (new[] { ("claude-code", "sonnet"), ("codex", "") }.FirstOrDefault(agent => core.Models.Cached(agent.Item1) is { Status: ModelDiscoveryStatus.Ok, Models.Count: > 0 } list
                && (agent.Item2.Length == 0 || ModelSelection.Find(list.Models, agent.Item2) is not null)) is { Item1: { } ready } agent) return Agent + ready + "|" + agent.Item2;
        return models.FirstOrDefault() is { } local ? OpenCode + local.Id : "";
    }

    /// <summary>How well a model suits talking: free with OpenCode itself, made to be quick, able to think briefly.</summary>
    private static int Quick(ModelInfo model) =>
        (model.Id.StartsWith("opencode/", StringComparison.Ordinal) && model.Id.EndsWith("-free", StringComparison.Ordinal) ? 4 : 0)
        + (new[] { "flash", "lightning", "fast", "mini", "haiku", "nano" }.Any(word => model.Id.Contains(word, StringComparison.OrdinalIgnoreCase)) ? 2 : 0)
        + (model.Efforts.Contains("low", StringComparer.Ordinal) || model.Efforts.Contains("minimal", StringComparer.Ordinal) ? 1 : 0);

    /// <summary>
    /// True when the picked model is not in its agent's freshly read list any more. Spino keeps the choice (it never switches by itself) and says so,
    /// instead of failing at every request with a message about a transport. A list that is old or could not be read proves nothing.
    /// </summary>
    public static bool Withdrawn(TrexCore core, string setting)
    {
        var (id, model) = setting.StartsWith(OpenCode, StringComparison.Ordinal) ? ("opencode", setting[OpenCode.Length..])
            : setting.StartsWith(Agent, StringComparison.Ordinal) ? Split(setting[Agent.Length..]) : ("", "");
        return model.Length > 0 && core.Models.Cached(id) is { Status: ModelDiscoveryStatus.Ok, IsLastKnown: false, IsCached: false, Models.Count: > 0 } list
            && core.Settings.AgentOptions.GetValueOrDefault(id) is not { CustomModel: true }
            && ModelSelection.Find(list.Models, model) is null;
    }

    /// <summary>The short name of the model a setting picks, for the chip at the top ("deepseek-v4.1-flash-free").</summary>
    public static string Describe(string setting) =>
        setting.StartsWith(OpenCode, StringComparison.Ordinal) ? ShortModel(setting[OpenCode.Length..])
        : setting.StartsWith(Api, StringComparison.Ordinal) ? ShortModel(Split(setting[Api.Length..]).Item2)
        : setting.StartsWith(Agent, StringComparison.Ordinal) ? Split(setting[Agent.Length..]) is var (id, model) && model.Length > 0 ? ShortModel(model) : id
        : "";

    /// <summary>"opencode/deepseek-v4.1-flash-free" or "openai/gpt-oss-20b" → the part after the last slash.</summary>
    public static string ShortModel(string model)
    {
        var slash = model.LastIndexOf('/');
        return slash >= 0 && slash < model.Length - 1 ? model[(slash + 1)..] : model;
    }

    private static string Friendly(string id) => ShortModel(id);

    /// <summary>The thinker for a setting, with the direct fast model as a backup when one has a key. Null when nothing can think.</summary>
    public static ISpinoThinker? Create(TrexCore core, ISpinoTools tools, string setting, SpinoEndpoint? backup, SpinoOpenCode? openCode, string language = "ar-en",
        SpinoBridge? bridge = null)
    {
        _ = backup;   // no silent second model: the chosen one answers, or Spino says why it can't
        if (setting.StartsWith(Api, StringComparison.Ordinal))
        {
            var (provider, model) = Split(setting[Api.Length..]);
            if (SpinoProviders.Endpoint(core.Platform, core.Settings.Providers, provider, model, speech: false) is { } endpoint)
                return new SpinoModel(tools, endpoint) { Language = language };
            var name = SpinoProviders.Find(provider, core.Settings.Providers)?.Name ?? provider;
            return new SpinoUnavailable(ShortModel(model), $"{name} has no key saved. Add it in Spino's settings, or pick another model.");
        }
        if (setting.StartsWith(OpenCode, StringComparison.Ordinal))
        {
            var model = setting[OpenCode.Length..];
            // A model from a service the person set up in OpenCode (OpenAI-compatible): Spino talks to that service itself, with the
            // model and key OpenCode uses. As fast as the model is, and the same whatever OpenCode's version or background service does.
            var (direct, why) = SpinoOpenCodeDirect.Resolve(model);
            if (direct is not null)
            {
                core.Log.Write("spino_opencode_direct", new { provider = direct.ProviderId, model = direct.Model });
                return new SpinoDirectThinker(tools, direct, "OpenCode · " + ShortModel(model), language, core.Log);
            }
            core.Log.Write("spino_opencode_through_opencode", new { why });
            // OpenCode runs Spino's own agent with Spino's tools: its own server first (fastest), one run per request when that can't run.
            if (openCode is not null) openCode.Tools = bridge?.HttpOrRelay;
            var shared = AgentAsker(core, "opencode", model, bridge?.Spec);
            return openCode is not null
                ? bridge is not null
                    ? new SpinoToolThinker("OpenCode · " + ShortModel(model), (system, text, ct) => openCode.AskAsync(model, system, text, ct, shared), bridge, core.Log)
                    {
                        Language = language,
                        ToolsKept = () => openCode.AnsweredWithTools,
                        // OpenCode 1 has a server of its own kind (SpinoOpenCode's).
                        Session = async ct => await openCode.MajorAsync(ct).ConfigureAwait(false) < 2 ? null
                            : await KeptAsync(core, "opencode", model, bridge.Spec, ct).ConfigureAwait(false),
                        Fallback = new SpinoOpenCodeThinker(tools, "OpenCode · " + ShortModel(model), model,
                            (system, text, ct) => openCode.AskAsync(model, system, text, ct, shared), core.Log, askSeconds: 100) { Language = language },
                    }
                    : new SpinoOpenCodeThinker(tools, "OpenCode · " + ShortModel(model), model, (system, text, ct) => openCode.AskAsync(model, system, text, ct, shared), core.Log, askSeconds: 100) { Language = language }
                : new SpinoUnavailable(ShortModel(model), "OpenCode isn't found on this computer, so " + ShortModel(model) + " can't answer. Install OpenCode or pick another model.");
        }
        if (setting.StartsWith(Agent, StringComparison.Ordinal))
        {
            var (id, model) = Split(setting[Agent.Length..]);
            var name = core.Registry.Get(id)?.Name ?? id;
            var label = name + (model.Length > 0 ? " · " + ShortModel(model) : "");
            if (core.Registry.Get(id) is null || core.Registry.DetectionForRun(id).Status is not (AgentStatus.Supported or AgentStatus.Available))
                return new SpinoUnavailable(label, name + " isn't ready on this computer (not installed or not signed in). Pick another model.");
            // A model Ollama runs here is called directly, with real tool calls, like any provider: an agent run around it only made it
            // slower and left it to write its steps as text. One that can't call tools still goes that way.
            var info = id == "ollama" && model.Length > 0 && !OllamaAdapter.IsCloudModel(model) && OllamaAdapter.Endpoint().IsLoopback
                ? ModelSelection.Find(core.Models.Cached(id)?.Models ?? [], model) ?? new ModelInfo { Id = model } : null;
            if (info is not null && info.Tools != false)
            {
                var path = core.Registry.DetectionForRun(id).Path ?? "";
                var direct = new SpinoModel(tools, new SpinoEndpoint("ollama-local", name, new Uri(OllamaAdapter.Endpoint(), "v1").ToString(), model, null))
                {
                    Language = language,
                    LocalContext = SpinoModel.ContextFor(core.Settings.AgentOptions.GetValueOrDefault(id)?.ContextWindow, info.ContextWindow),
                    StartLocalServer = ct => OllamaAdapter.StartServerAsync(path, ct),
                };
                return info.Tools == true ? direct : new SpinoBackedThinker(direct, ThroughAgent());
            }
            return ThroughAgent();

            // The agent works with Spino's tools in its own loop: one run per request.
            ISpinoThinker ThroughAgent() => bridge is not null
                ? new SpinoToolThinker(label, AgentAsker(core, id, model, bridge.Spec), bridge, core.Log)
                {
                    Language = language,
                    Session = ct => KeptAsync(core, id, model, bridge.Spec, ct),
                    Fallback = new SpinoOpenCodeThinker(tools, label, model, AgentAsker(core, id, model), core.Log, askSeconds: 150) { Language = language },
                }
                : new SpinoOpenCodeThinker(tools, label, model, AgentAsker(core, id, model), core.Log, askSeconds: 150) { Language = language };
        }
        return null;
    }

    public static (string, string) Split(string value)
    {
        var bar = value.IndexOf('|');
        return bar < 0 ? (value, "") : (value[..bar], value[(bar + 1)..]);
    }
}

/// <summary>The chosen mind first; when it gives no answer at all, the direct fast model answers instead.</summary>
public sealed class SpinoBackedThinker : ISpinoThinker
{
    private readonly ISpinoThinker primary;
    private readonly ISpinoThinker backup;
    private ISpinoThinker _used;

    public SpinoBackedThinker(ISpinoThinker primary, ISpinoThinker backup)
    {
        this.primary = primary;
        this.backup = backup;
        _used = primary;
    }

    public string Label => _used.Label;

    public Action<string, JsonElement>? ToolStarting
    {
        get => primary.ToolStarting;
        set { primary.ToolStarting = value; backup.ToolStarting = value; }
    }

    public Action<SpinoToolRun>? ToolFinished
    {
        get => primary.ToolFinished;
        set { primary.ToolFinished = value; backup.ToolFinished = value; }
    }

    public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) =>
        _used.SayAsync(said, done, history, cancellationToken);

    public bool Steer(string words) => _used.Steer(words);

    public Task WarmAsync(CancellationToken cancellationToken) => primary.WarmAsync(cancellationToken);

    public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        _used = primary;
        var result = await primary.RunAsync(said, history, speak, cancellationToken).ConfigureAwait(false);
        if (!result.Failed || result.Tools.Count > 0 || result.Reply.Length > 0) return result;
        _used = backup;
        return await backup.RunAsync(said, history, speak, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The chosen model when it can't be reached: every request gets the reason, and no other model answers instead.</summary>
public sealed class SpinoUnavailable(string label, string reason) : ISpinoThinker
{
    public string Label { get; } = label;
    public Action<string, JsonElement>? ToolStarting { get; set; }
    public Action<SpinoToolRun>? ToolFinished { get; set; }

    public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    public Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken) =>
        Task.FromResult(new SpinoModelResult("", [], -1, -1, 0, "", true, reason));
}

/// <summary>The model's service refused the prompt as too long; <see cref="Limit"/> is the most characters it named, when it named one.</summary>
public sealed class SpinoPromptTooLongException(int? limit, string message) : HttpRequestException(message)
{
    public int? Limit { get; } = limit;

    /// <summary>The exception for a service's refusal, or null when the refusal isn't about the prompt's length.</summary>
    public static SpinoPromptTooLongException? From(string service, string refusal)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(refusal, @"(?i)(too long|too large|too many (characters|tokens)|maximum context|context length|exceeds? (the )?(max|limit))"))
            return null;
        var named = System.Text.RegularExpressions.Regex.Match(refusal, @"(?i)max(?:imum)?\D{0,20}?(\d[\d,]{2,8})");
        int? limit = named.Success && int.TryParse(named.Groups[1].Value.Replace(",", ""), out var n) && n >= 500 ? n : null;
        // A limit in tokens: about three characters each, kept on the safe side.
        if (limit is { } count && System.Text.RegularExpressions.Regex.IsMatch(refusal, @"(?i)tokens")) limit = count * 3;
        return new SpinoPromptTooLongException(limit, service + " said the request was too long.");
    }
}
