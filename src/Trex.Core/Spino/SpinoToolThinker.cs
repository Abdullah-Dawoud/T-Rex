using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>
/// A model that has Spino's tools itself (OpenCode, Codex, Claude Code, Gemini… started with the "spino" MCP server): one request is
/// one run, in which the model calls Spino's tools in its own loop, each one the moment it decides on it, and ends with its words to
/// the person. Spino sees every call as it happens (its pointer, the step it's on, a drafted message), through <see cref="SpinoBridge"/>.
/// </summary>
public sealed class SpinoToolThinker(string label, Func<string, string, CancellationToken, Task<string>> run, SpinoBridge bridge,
    TrexLog? log = null, int seconds = 150) : ISpinoThinker
{
    public string Label { get; } = label;
    public Action<string, JsonElement>? ToolStarting { get; set; }
    public Action<SpinoToolRun>? ToolFinished { get; set; }

    /// <summary>The language the person speaks, from Spino's settings.</summary>
    public string Language { get; set; } = "ar-en";

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>
    /// Spino's other way with the same model: the model writes the steps and Spino runs them itself, with no tool connection to the agent.
    /// Used when the agent turns out not to have Spino's tools, so the request is still done (and every later one goes that way).
    /// </summary>
    public ISpinoThinker? Fallback { get; set; }

    /// <summary>
    /// The same agent kept running between requests (<see cref="ISpinoSession"/>), or null where it can't be: the agent is then run once
    /// per request.
    /// </summary>
    public Func<CancellationToken, Task<ISpinoSession?>>? Session { get; set; }

    private readonly SpinoSteering _steering = new();
    private bool _sawTools, _withoutTools;

    /// <summary>
    /// For a route whose agent keeps Spino's tools connected between requests (Spino's own OpenCode server): true when that route says it
    /// has them, so a request with no new connection still counts as one with tools.
    /// </summary>
    public Func<bool>? ToolsKept { get; set; }

    public bool Steer(string words) => _steering.Add(words) || Fallback?.Steer(words) == true;

    public async Task WarmAsync(CancellationToken cancellationToken)
    {
        if (Session is not null && await Session(cancellationToken).ConfigureAwait(false) is { Unusable: false } session)
            await session.StartAsync(Rules, cancellationToken).ConfigureAwait(false);
    }

    private string Rules => SpinoModel.Rules(Language) + Mark;

    public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        if (_withoutTools && Fallback is { } other) return await ViaFallbackAsync(other, said, history, speak, cancellationToken).ConfigureAwait(false);
        var connectionsBefore = bridge.Connections;
        var clock = Stopwatch.StartNew();
        long firstAction = -1, firstWord = -1;
        var runs = new List<SpinoToolRun>();
        await OneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        var released = false;
        // The bridge serves one request at a time: its calls are this request's.
        SentenceSplitter? opening = null;
        _steering.Open();
        bridge.Halted = false;
        // Stopped by the person: whatever the agent still decides on isn't run.
        using var halt = cancellationToken.Register(() => bridge.Halted = true);
        bridge.Steering = _steering;
        bridge.Working = KeepAlive;
        bridge.ToolStarting = (tool, arguments) =>
        {
            KeepAlive();
            // What it said before this step is heard now, a finished sentence or not.
            opening?.Flush();
            if (firstAction < 0) firstAction = clock.ElapsedMilliseconds;
            ToolStarting?.Invoke(tool, arguments);
        };
        bridge.ToolFinished = done =>
        {
            KeepAlive();
            lock (runs) runs.Add(done);
            ToolFinished?.Invoke(done);
        };
        // What it says before its first step is heard sentence by sentence as it writes; what it says between steps isn't; its last
        // words are the reply.
        var spoken = new List<string>();
        opening = new SentenceSplitter(Say);
        void Say(string sentence)
        {
            sentence = Marked(sentence).Reply;
            lock (spoken)
            {
                if (sentence.Length == 0 || spoken.Contains(sentence)) return;
                if (firstWord < 0) firstWord = clock.ElapsedMilliseconds;
                spoken.Add(sentence);
            }
            speak?.Invoke(sentence);
        }
        List<SpinoToolRun> Done() { lock (runs) return [.. runs]; }
        try
        {
            string text;
            try
            {
                var ask = new SpinoAsk(Rules, history, said, words => { KeepAlive(); opening.Add(words); });
                try { text = await AskAsync(ask, cancellationToken).ConfigureAwait(false); }
                // The connection to the model dropped before anything was done or said (its server ended, the computer slept): it is started again
                // and asked once more. After a first step or word nothing is repeated.
                catch (Exception ex) when (Dropped(ex) && Done().Count == 0 && firstAction < 0 && spoken.Count == 0 && !cancellationToken.IsCancellationRequested)
                {
                    log?.Error("spino_agent_asked_again", ex, new { label = Label });
                    text = await AskAsync(ask, cancellationToken).ConfigureAwait(false);
                }
                opening.Flush();
                // Something the person said that no step's result carried to it: it hears that now, before the request counts as done.
                for (var line = said; _steering.TakeOrClose() is { } more; line = more)
                {
                    history = [.. history, new SpinoChatLine(true, line), new SpinoChatLine(false, Marked(Clean(text)).Reply)];
                    said = more;
                    text = await AskAsync(new SpinoAsk(Rules, history, more, Note: "(" + SpinoSteering.Meaning + ")"), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (Broke(ex))
            {
                log?.Error("spino_agent_failed", ex, new { label = Label });
                var doneSoFar = Done();
                return new SpinoModelResult(string.Join(" ", spoken), doneSoFar, firstWord, firstAction, clock.ElapsedMilliseconds, "",
                    doneSoFar.Count == 0 && spoken.Count == 0, ex.Message);
            }
            var (reply, kind) = Marked(Clean(text));
            var all = Done();
            if (bridge.Connections > connectionsBefore || all.Count > 0 || ToolsKept?.Invoke() == true || _session?.HasTools == true) _sawTools = true;
            // The message needed an action and no tool ran (whatever the model wrote about why): it is asked once more, told plainly that
            // its tools work. Nothing here depends on its wording, only on what it marked and on which tools really ran.
            if (all.Count == 0 && kind is "blocked" or "acted" && _sawTools)
            {
                log?.Write("spino_agent_no_action", new { label = Label, kind });
                try
                {
                    text = await AskAsync(new SpinoAsk(Rules, history, _session is null ? said : "", Note: Retry, Aside: true), cancellationToken).ConfigureAwait(false);
                    (reply, kind) = Marked(Clean(text));
                }
                catch (Exception ex) when (Broke(ex)) { log?.Error("spino_agent_failed", ex, new { label = Label }); }
                all = Done();
                // Still nothing: Spino runs the steps itself (the model only writes them).
                if (all.Count == 0 && kind is "blocked" or "acted" && Fallback is { } retryWay)
                {
                    Release();
                    return await ViaFallbackAsync(retryWay, said, history, speak, cancellationToken,
                        "the model didn't use its tools, so Spino ran the steps itself").ConfigureAwait(false);
                }
            }
            // The agent never connected to Spino's tools (it was started without them, or couldn't start them): whatever it said, it
            // couldn't act. The same request goes the other way, where Spino runs the steps itself.
            if (!_sawTools && all.Count == 0 && Fallback is { } fallback)
            {
                _withoutTools = true;
                log?.Write("spino_agent_without_tools", new { label = Label });
                Release();
                return await ViaFallbackAsync(fallback, said, history, speak, cancellationToken).ConfigureAwait(false);
            }
            if (reply.Length == 0 && spoken.Count == 0 && all.Count == 0)
                return new SpinoModelResult("", all, firstWord, firstAction, clock.ElapsedMilliseconds, "", true, "The model ended without an answer and did nothing.");
            if (reply.Length == 0 && spoken.Count == 0 && all.Count > 0)
                reply = await SayAsync(said, string.Join("; ", all.Select(r => r.Name + " -> " + Shorten(r.Result.GetRawText(), 300))), history, cancellationToken)
                    .ConfigureAwait(false) ?? "";
            // Its last words, unless they are the ones already heard as it wrote them.
            var heard = string.Join(" ", spoken);
            if (reply.Length > 0 && OneLine(reply) != OneLine(heard)) { Say(reply); reply = string.Join(" ", spoken); }
            else if (reply.Length == 0) reply = heard;
            return new SpinoModelResult(reply, all, firstWord, firstAction, clock.ElapsedMilliseconds, "");
        }
        finally { if (!released) Release(); }

        void Release()
        {
            released = true;
            bridge.ToolStarting = null;
            bridge.ToolFinished = null;
            bridge.Working = null;
            bridge.Steering = null;
            _steering.Close();
            OneAtATime.Release();
        }
    }

    /// <summary>The way to the model broke, as opposed to the model refusing, being out of quota or taking too long.</summary>
    internal static bool Dropped(Exception ex) => ex is IOException or HttpRequestException
        || ex is InvalidOperationException && ex.Message.EndsWith(": Transport", StringComparison.Ordinal);

    private static bool Broke(Exception ex) =>
        ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException;

    private static async Task<SpinoModelResult> ViaFallbackAsync(ISpinoThinker other, string said, IReadOnlyList<SpinoChatLine> history,
        Action<string>? speak, CancellationToken cancellationToken, string note = "the agent didn't get Spino's tools, so Spino ran the steps itself")
    {
        var result = await other.RunAsync(said, history, speak, cancellationToken).ConfigureAwait(false);
        return result with { Note = note };
    }

    public async Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken)
    {
        try
        {
            var text = Marked(Clean(await AskAsync(new SpinoAsk(Rules, history, ISpinoThinker.DoneMessage(said, done), Aside: true), cancellationToken, words: true)
                .ConfigureAwait(false))).Reply;
            return text.Length > 0 ? text : null;
        }
        catch (Exception ex) when (Broke(ex))
        {
            log?.Error("spino_say_failed", ex, new { label = Label });
            return null;
        }
    }

    private CancellationTokenSource? _limit;

    /// <summary>
    /// The agent is working (it just called one of Spino's tools, or the tool it called is at work): its time starts again. A long job is
    /// never cut off while it works; only an agent that goes quiet for <c>seconds</c> is.
    /// </summary>
    private void KeepAlive()
    {
        try { _limit?.CancelAfter(TimeSpan.FromSeconds(seconds)); }
        catch (ObjectDisposedException) { }
    }

    private ISpinoSession? _session;

    /// <param name="words">Only a sentence is asked for, maybe while a request runs: that one's time and tools are not touched.</param>
    private async Task<string> AskAsync(SpinoAsk ask, CancellationToken cancellationToken, bool words = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        if (!words) _limit = limit;
        ask = ask with { Note = "(Now: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm, dddd", System.Globalization.CultureInfo.InvariantCulture) + ")"
            + (SpinoWorkStyle.Note is { Length: > 0 } style ? "\n" + style : "") + (ask.Note.Length > 0 ? "\n" + ask.Note : "") };
        try
        {
            _session = Session is null ? null : await Session(limit.Token).ConfigureAwait(false);
            if (_session is { Unusable: false } session)
            {
                try { return await session.AskAsync(ask, limit.Token).ConfigureAwait(false); }
                // The kept agent broke down before it did anything (the model's own refusal is an answer, not a breakdown): this once, the
                // agent is run on its own.
                catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException && !ex.Message.StartsWith("The model failed: ", StringComparison.Ordinal))
                {
                    log?.Error("spino_session_failed", ex, new { label = Label });
                    if (session.HasTools) throw;
                }
            }
            _session = null;
            var answer = await run(ask.Rules, Message(ask.History, ask.Said) + ask.Note, limit.Token).ConfigureAwait(false);
            // An agent that was stopped may answer nothing instead of saying it was stopped.
            cancellationToken.ThrowIfCancellationRequested();
            return answer;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested) { throw new OperationCanceledException(cancellationToken); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (limit.IsCancellationRequested)
            {
                // Given up: a step still at work ends too, or it would go on for nobody, and get in the way of the model asked instead.
                if (!words) bridge.GiveUp();
                throw new TimeoutException("The model stopped answering: nothing came for " + seconds + " seconds.");
            }
            // Something inside gave up waiting (a connection, a server): say what, not a time limit that wasn't reached.
            throw new IOException("The connection to the model stopped: " + ex.Message, ex);
        }
    }

    /// <summary>How the model says what its reply was, in a word Spino reads and never shows: so whether an action was skipped doesn't depend on how it worded it.</summary>
    internal const string Mark = "\nEnd your reply with one tag: [acted] if you did it with your tools, [talk] if the message needed no action, "
        + "[blocked] if it needed an action you didn't do.";

    internal const string Retry = "\nYou used no tool for this. Your tools are connected and working right now: do it with them, then reply.";

    /// <summary>The reply without its tag, and the tag ("acted", "talk", "blocked", or "" when it gave none).</summary>
    public static (string Reply, string Kind) Marked(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\s*\[(acted|talk|blocked)\]\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var kind = match.Success ? match.Groups[1].Value.ToLowerInvariant() : "";
        var reply = match.Success ? text[..match.Index] : text;
        // A tag left anywhere else is dropped too, so it is never shown or said.
        reply = System.Text.RegularExpressions.Regex.Replace(reply, @"\s*\[(acted|talk|blocked)\]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        return (reply, kind);
    }

    /// <summary>The talk so far (context only) and what the person just said.</summary>
    public static string Message(IReadOnlyList<SpinoChatLine> history, string said)
    {
        var builder = new StringBuilder();
        if (SpinoChatLine.BackgroundOf(history) is { Length: > 0 } background) builder.AppendLine(background).AppendLine();
        if (history.Any(line => !line.Background))
        {
            builder.AppendLine("Conversation so far (context; what it asked for is already done):");
            foreach (var line in history.Where(line => !line.Background).TakeLast(6)) builder.Append(line.FromPerson ? "Person: " : "Spino: ").AppendLine(OneLine(line.Text));
            builder.AppendLine();
        }
        builder.Append("Person: ").AppendLine(said);
        return builder.ToString();
    }

    /// <summary>The model's last words, without code fences or a leftover JSON wrapper.</summary>
    public static string Clean(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith("```", StringComparison.Ordinal)) value = value.Trim('`').Trim();
        if (value.StartsWith('{') && value.EndsWith('}'))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                if (document.RootElement.TryGetProperty("say", out var say) && say.ValueKind == JsonValueKind.String) value = say.GetString() ?? "";
            }
            catch (JsonException) { }
        }
        return value.Trim();
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string Shorten(string text, int most) => text.Length <= most ? text : text[..most] + "…";
}
