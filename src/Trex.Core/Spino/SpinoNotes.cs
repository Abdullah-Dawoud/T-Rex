using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Trex.Core.Spino;

/// <summary>A tool Spino called for an earlier message.</summary>
public sealed record SpinoPastCall(
    [property: JsonPropertyName("tool")] string Name,
    [property: JsonPropertyName("args")] JsonElement Arguments,
    [property: JsonPropertyName("ok")] bool Ok);

/// <summary>
/// The note of what Spino's tools did for an earlier message ("[done: open_app: paint]"). Spino's app writes it, never the model: a model
/// that finds it at the end of its own earlier answers learns to write one instead of calling the tool, and one that finds only words
/// there learns to say it's done. So a chat model gets its earlier steps as the calls they were (or, where those aren't known, the note
/// with the person's next message), and a note it writes itself is never shown, said or remembered.
/// </summary>
public static partial class SpinoNotes
{
    private const string Start = "[done:";

    [GeneratedRegex(@"\s*\[done:[^\]]*(\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Note();

    public static string Of(string done) => Start + " " + done.Replace('[', '(').Replace(']', ')') + "]";

    /// <summary>The words without any note in them.</summary>
    public static string Without(string text) => text.Contains(Start, StringComparison.OrdinalIgnoreCase) ? Note().Replace(text, "").Trim() : text;

    /// <summary>The most characters the arguments of earlier calls take in a request; older ones go as notes.</summary>
    private const int MostArguments = 4_000;

    /// <summary>The calls of a finished request, to be remembered; null when they are too long to go along with later ones.</summary>
    public static IReadOnlyList<SpinoPastCall>? CallsOf(IReadOnlyList<SpinoToolRun> runs)
    {
        var calls = runs.TakeLast(14).Where(run => run.Arguments.ValueKind == JsonValueKind.Object).Select(run => new SpinoPastCall(run.Name, run.Arguments,
            !(run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False))).ToList();
        return calls.Count > 0 && Length(calls) <= MostArguments ? calls : null;
    }

    private static int Length(IReadOnlyList<SpinoPastCall> calls) => calls.Sum(call => call.Arguments.GetRawText().Length);

    /// <summary>
    /// Adds the talk so far and the new message to a request. <paramref name="withCalls"/>: earlier steps go as calls (a request that
    /// offers no tools can't have any).
    /// </summary>
    public static void AddTalk(JsonArray messages, IReadOnlyList<SpinoChatLine> talk, string said, bool withCalls)
    {
        var note = "";
        var asCalls = new HashSet<int>();
        for (int i = talk.Count - 1, used = 0; withCalls && i >= 0; i--)
            if (talk[i].Calls is { Count: > 0 } calls && (used += Length(calls)) <= MostArguments) asCalls.Add(i);
        for (var i = 0; i <= talk.Count; i++)
        {
            var line = i < talk.Count ? talk[i] : new SpinoChatLine(true, said);
            if (line.FromPerson)
            {
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = note.Length > 0 ? note + "\n" + line.Text : line.Text });
                note = "";
                continue;
            }
            var words = Without(line.Text);
            if (asCalls.Contains(i))
            {
                var ids = line.Calls!.Select((_, n) => $"past_{i}_{n}").ToList();
                messages.Add(new JsonObject
                {
                    ["role"] = "assistant", ["content"] = null,
                    ["tool_calls"] = new JsonArray(line.Calls!.Select((call, n) => (JsonNode)new JsonObject
                    {
                        ["id"] = ids[n], ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments.GetRawText() },
                    }).ToArray()),
                });
                for (var n = 0; n < ids.Count; n++)
                    messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = ids[n], ["content"] = line.Calls![n].Ok ? "{\"ok\":true}" : "{\"ok\":false}" });
                if (words.Length > 0) messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = words });
                continue;
            }
            note = string.Concat(Note().Matches(line.Text).Select(match => match.Value.Trim()));
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = words.Length > 0 ? words : "…" });
        }
    }

    /// <summary>Passes streamed words on without the notes in them.</summary>
    internal sealed class Filter(Action<string> words)
    {
        private readonly StringBuilder _held = new();

        /// <summary>True when the model wrote a note itself.</summary>
        public bool Found { get; private set; }

        public void Add(string text)
        {
            _held.Append(text);
            while (_held.Length > 0)
            {
                var value = _held.ToString();
                var at = value.IndexOf('[');
                if (at != 0) { Pass(at < 0 ? value.Length : at); continue; }
                if (value.StartsWith(Start, StringComparison.OrdinalIgnoreCase))
                {
                    Found = true;
                    var end = value.IndexOf(']');
                    if (end < 0) return;
                    _held.Remove(0, end + 1);
                }
                else if (Start.StartsWith(value, StringComparison.OrdinalIgnoreCase)) return;   // may still become one
                else Pass(1);
            }
        }

        public void Flush()
        {
            if (_held.Length > 0 && !_held.ToString().StartsWith(Start, StringComparison.OrdinalIgnoreCase)) Pass(_held.Length);
            _held.Clear();
        }

        private void Pass(int length)
        {
            var text = _held.ToString(0, length);
            _held.Remove(0, length);
            words(text);
        }
    }
}
