using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trex.Core.Spino;

/// <summary>
/// What the person says while Spino is working on their request. It reaches the model with the result of its next step (or as one more
/// message when it takes no further step), so the work goes on from where it is: nothing is thrown away and started over because the
/// person added a word. A step the model decided on before it heard them isn't run first; it is asked to decide again.
/// </summary>
public sealed class SpinoSteering
{
    /// <summary>A step whose arguments are longer than this is run anyway: writing it all again would cost the person far more than the step.</summary>
    internal const int LongStep = 1500;

    private readonly object _gate = new();
    private readonly List<string> _words = [];
    private bool _open;

    /// <summary>Hears the person's words. False when no request is running: they are then a request of their own.</summary>
    public bool Add(string words)
    {
        lock (_gate)
        {
            if (!_open) return false;
            _words.Add(words);
            return true;
        }
    }

    /// <summary>True while the person's words wait to be told to the model.</summary>
    public bool Waiting { get { lock (_gate) return _words.Count > 0; } }

    /// <summary>A request begins: words said from now on belong to it.</summary>
    public void Open() { lock (_gate) { _words.Clear(); _open = true; } }

    /// <summary>The words not told to the model yet, or null.</summary>
    public string? Take()
    {
        lock (_gate)
        {
            if (_words.Count == 0) return null;
            var words = string.Join(" / ", _words);
            _words.Clear();
            return words;
        }
    }

    /// <summary>The request is done, unless the person said something the model hasn't heard: then those words, and it stays open.</summary>
    public string? TakeOrClose()
    {
        lock (_gate)
        {
            if (Take() is { } words) return words;
            _open = false;
            return null;
        }
    }

    public void Close() { lock (_gate) { _words.Clear(); _open = false; } }

    /// <summary>What the model is told with the person's new words.</summary>
    public const string Meaning = "The person said this just now, while you work. If it stops or changes the job, do that at once. If it adds to "
        + "the job, go on from where you are with both. If it is another request, do it now, then finish what still matters. Your last words answer this too.";

    /// <summary>The answer to a step decided on before the person spoke, or null when the step is to run.</summary>
    public JsonElement? Hold(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.Object && arguments.GetRawText().Length > LongStep) return null;
        return Take() is { } words
            ? JsonSerializer.SerializeToElement(new { ok = true, not_run_yet = true, person_just_said = words, what_to_do = Meaning + " This step was not run: call it again if it still fits." })
            : null;
    }

    /// <summary>A step's result, with what the person said while it ran.</summary>
    public JsonElement With(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || Take() is not { } words) return result;
        var with = JsonNode.Parse(result.GetRawText())!.AsObject();
        with["person_just_said"] = words;
        with["what_to_do"] = Meaning;
        return JsonSerializer.SerializeToElement(with);
    }

    /// <summary>The words as a message of their own, when the model took no further step after them.</summary>
    public static string AsMessage(string words) => words + "\n(" + Meaning + ")";
}

/// <summary>
/// What an agent kept running between requests already knows of the talk, so each request tells it only what is new. A talk it doesn't
/// know (another chat, a cleared one) starts a new session.
/// </summary>
public sealed class SpinoKnownTalk
{
    private string? _said, _reply, _opening;

    /// <summary>True once the session was told anything.</summary>
    public bool Started { get; private set; }

    public void Begin() => Started = true;

    /// <summary>The lines of <paramref name="history"/> this session hasn't seen, or null when it doesn't know this talk at all.</summary>
    public IReadOnlyList<SpinoChatLine>? New(IReadOnlyList<SpinoChatLine> history, bool aside = false)
    {
        if (aside && Started) return [];
        if (_said is null) return null;
        var last = -1;
        for (var i = history.Count - 1; i >= 0 && last < 0; i--)
            if (history[i].FromPerson && history[i].Text == _said) last = i;
        if (last < 0) return null;
        // The same words, but another answer after them: another chat that began alike.
        if (last + 1 < history.Count && !history[last + 1].FromPerson && _reply is { Length: > 0 } && !Its(history[last + 1].Text)) return null;
        var lines = new List<SpinoChatLine>();
        // What stands before the talk (the chat's folder and its files), when it changed since.
        if (SpinoChatLine.BackgroundOf(history) is { Length: > 0 } opening && opening != _opening) lines.Add(new SpinoChatLine(false, opening, Background: true));
        for (var i = last + 1; i < history.Count; i++)
        {
            // Its own answer to that request.
            if (!history[i].FromPerson && Its(history[i].Text)) continue;
            lines.Add(history[i]);
        }
        return lines;
    }

    /// <summary>Whether a line holds the answer this session gave (what it said before its steps may stand in front of it).</summary>
    private bool Its(string line) => _reply is { Length: > 0 } reply && line.Contains(reply.Length > 60 ? reply[..60] : reply, StringComparison.Ordinal);

    /// <summary>The session was told all of <paramref name="history"/> and <paramref name="said"/>, and answered <paramref name="reply"/>.</summary>
    public void Told(IReadOnlyList<SpinoChatLine> history, string said, string reply)
    {
        Started = true;
        _said = said;
        _reply = reply;
        _opening = SpinoChatLine.BackgroundOf(history);
    }

    public void Forget()
    {
        _said = _reply = _opening = null;
        Started = false;
    }
}

/// <summary>One request to an agent that Spino keeps running.</summary>
/// <param name="Rules">Spino's standing instructions: the same for every request, so the session is started with them.</param>
/// <param name="Said">The person's words, with anything that goes with them.</param>
/// <param name="Words">Gets the model's words as it writes them, until its first step.</param>
/// <param name="Note">What goes with the words but isn't the person's (the time, how to end the reply).</param>
/// <param name="Aside">A word to the model between two requests (try again, say what you did): not a line of the talk.</param>
public sealed record SpinoAsk(string Rules, IReadOnlyList<SpinoChatLine> History, string Said, Action<string>? Words = null, string Note = "", bool Aside = false);

/// <summary>An agent kept running for Spino: no start-up, no settings to read and no tools to connect at each request.</summary>
public interface ISpinoSession : IAsyncDisposable
{
    /// <summary>True once it proved it can't be used like this on this computer: callers run the agent once per request instead.</summary>
    bool Unusable { get; }

    /// <summary>True when the agent said Spino's tools are connected.</summary>
    bool HasTools { get; }

    /// <summary>Gets it running ahead of the first request.</summary>
    Task StartAsync(string rules, CancellationToken cancellationToken);

    /// <summary>One request, the agent's own loop with Spino's tools, and the last thing it said.</summary>
    Task<string> AskAsync(SpinoAsk ask, CancellationToken cancellationToken);
}
