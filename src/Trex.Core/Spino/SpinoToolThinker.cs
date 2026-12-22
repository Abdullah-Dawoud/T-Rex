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

    private bool _sawTools, _withoutTools;

    /// <summary>
    /// For a route whose agent keeps Spino's tools connected between requests (Spino's own OpenCode server): true when that route says it
    /// has them, so a request with no new connection still counts as one with tools.
    /// </summary>
    public Func<bool>? ToolsKept { get; set; }

    public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        if (_withoutTools && Fallback is { } other) return await ViaFallbackAsync(other, said, history, speak, cancellationToken).ConfigureAwait(false);
        var connectionsBefore = bridge.Connections;
        var clock = Stopwatch.StartNew();
        long firstAction = -1;
        var runs = new List<SpinoToolRun>();
        await OneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        var released = false;
        // The bridge serves one request at a time: its calls are this request's.
        bridge.ToolStarting = (tool, arguments) =>
        {
            KeepAlive();
            if (firstAction < 0) firstAction = clock.ElapsedMilliseconds;
            ToolStarting?.Invoke(tool, arguments);
        };
        bridge.ToolFinished = done =>
        {
            KeepAlive();
            lock (runs) runs.Add(done);
            ToolFinished?.Invoke(done);
        };
        try
        {
            string text;
            var message = Message(history, said) + Mark;
            try { text = await AskAsync(SpinoModel.Instructions(DateTime.Now, Language), message, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
            {
                log?.Error("spino_agent_failed", ex, new { label = Label });
                List<SpinoToolRun> doneSoFar;
                lock (runs) doneSoFar = [.. runs];
                return new SpinoModelResult("", doneSoFar, -1, firstAction, clock.ElapsedMilliseconds, "", doneSoFar.Count == 0, ex.Message);
            }
            var (reply, kind) = Marked(Clean(text));
            List<SpinoToolRun> all;
            lock (runs) all = [.. runs];
            if (bridge.Connections > connectionsBefore || all.Count > 0 || ToolsKept?.Invoke() == true) _sawTools = true;
            // The message needed an action and no tool ran (whatever the model wrote about why): it is asked once more, told plainly that
            // its tools work. Nothing here depends on its wording, only on what it marked and on which tools really ran.
            if (all.Count == 0 && kind is "blocked" or "acted" && _sawTools)
            {
                log?.Write("spino_agent_no_action", new { label = Label, kind });
                try
                {
                    text = await AskAsync(SpinoModel.Instructions(DateTime.Now, Language), message + Retry, cancellationToken).ConfigureAwait(false);
                    (reply, kind) = Marked(Clean(text));
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
                { log?.Error("spino_agent_failed", ex, new { label = Label }); }
                lock (runs) all = [.. runs];
                // Still nothing: Spino runs the steps itself (the model only writes them).
                if (all.Count == 0 && kind is "blocked" or "acted" && Fallback is { } retryWay)
                {
                    OneAtATime.Release();
                    released = true;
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
                OneAtATime.Release();
                released = true;
                return await ViaFallbackAsync(fallback, said, history, speak, cancellationToken).ConfigureAwait(false);
            }
            if (reply.Length == 0 && all.Count > 0)
                reply = await SayAsync(said, string.Join("; ", all.Select(r => r.Name + " -> " + Shorten(r.Result.GetRawText(), 300))), history, cancellationToken)
                    .ConfigureAwait(false) ?? "";
            if (reply.Length > 0) speak?.Invoke(reply);
            return new SpinoModelResult(reply, all, clock.ElapsedMilliseconds, firstAction, clock.ElapsedMilliseconds, "");
        }
        finally
        {
            bridge.ToolStarting = null;
            bridge.ToolFinished = null;
            if (!released) OneAtATime.Release();
        }
    }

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
            var text = Marked(Clean(await AskAsync(SpinoModel.Instructions(DateTime.Now, Language), Message(history, ISpinoThinker.DoneMessage(said, done)), cancellationToken)
                .ConfigureAwait(false))).Reply;
            return text.Length > 0 ? text : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or System.ComponentModel.Win32Exception or TimeoutException or JsonException)
        {
            log?.Error("spino_say_failed", ex, new { label = Label });
            return null;
        }
    }

    private CancellationTokenSource? _limit;

    /// <summary>
    /// The agent is working (it just called one of Spino's tools): its time starts again. A long job is never cut off while it works;
    /// only an agent that goes quiet for <c>seconds</c> is.
    /// </summary>
    private void KeepAlive()
    {
        try { _limit?.CancelAfter(TimeSpan.FromSeconds(seconds)); }
        catch (ObjectDisposedException) { }
    }

    private async Task<string> AskAsync(string system, string message, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        _limit = limit;
        try { return await run(system, message, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (limit.IsCancellationRequested) throw new TimeoutException("The model stopped answering: nothing came for " + seconds + " seconds.");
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
        if (history.Count > 0)
        {
            builder.AppendLine("Conversation so far (context; what it asked for is already done):");
            foreach (var line in history.TakeLast(6)) builder.Append(line.FromPerson ? "Person: " : "Spino: ").AppendLine(OneLine(line.Text));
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
