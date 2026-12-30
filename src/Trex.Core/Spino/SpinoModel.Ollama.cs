using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;

namespace Trex.Core.Spino;

/// <summary>
/// A model that runs on this computer with Ollama, reached through Ollama's own API. The OpenAI-style address can't say how much context
/// a request needs, and Ollama's default (often 4,096 tokens) is smaller than Spino's instructions and tools: most of them were cut off
/// without a word. Here the context is asked for, thinking is off, and what changes from one request to the next comes last, so the model
/// reads the long part once. Every other service, Ollama's cloud models included, is reached exactly as before.
/// </summary>
public sealed partial class SpinoModel
{
    /// <summary>The least context a request of Spino's fits in, whatever smaller number is set for Ollama in T-Rex.</summary>
    internal const int LeastLocalContext = 8_192;

    /// <summary>Loading a model from disk and reading the first prompt can take minutes on an ordinary computer.</summary>
    private static readonly TimeSpan LocalWait = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions PlainLetters = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The context to ask Ollama for, in tokens.</summary>
    internal int LocalContext { get; init; } = OllamaAdapter.ToolContextTokens;

    /// <summary>Starts Ollama when it isn't answering; null when T-Rex can't.</summary>
    internal Func<CancellationToken, Task>? StartLocalServer { get; init; }

    private bool Local { get; } = RunsHere(endpoint);

    /// <summary>True for a model Ollama runs on this computer (its cloud models and a server elsewhere are not).</summary>
    internal static bool RunsHere(SpinoEndpoint endpoint) => endpoint.ProviderId == "ollama-local" && !OllamaAdapter.IsCloudModel(endpoint.Model)
        && Uri.TryCreate(endpoint.BaseUrl, UriKind.Absolute, out var address) && address.IsLoopback;

    /// <summary>The context for a model: the person's number for Ollama when it is enough, never more than the model has.</summary>
    internal static int ContextFor(int? chosen, long? most) =>
        (int)Math.Min(chosen is { } tokens ? Math.Max(tokens, LeastLocalContext) : OllamaAdapter.ToolContextTokens, most is > 0 ? most.Value : int.MaxValue);

    private async Task<string> StreamLocalAsync(JsonArray messages, IReadOnlyList<JsonObject> schemas, Action<string> onText,
        Action<int, string, string, string> onCall, CancellationToken cancellationToken)
    {
        var tools = new JsonArray(schemas.Select(schema => (JsonNode)schema.DeepClone()).ToArray());
        // About three characters to a token, on the safe side; the answer needs its own room.
        var room = Math.Max(4_000, (LocalContext - MaxTokens) * 3 - tools.ToJsonString(PlainLetters).Length);
        var body = new JsonObject
        {
            ["model"] = Endpoint.Model,
            ["messages"] = LocalMessages(messages, room),
            ["stream"] = true,
            ["think"] = Endpoint.Model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase) ? "low" : false,
            ["options"] = new JsonObject { ["temperature"] = 0.2, ["num_ctx"] = LocalContext, ["num_predict"] = MaxTokens },
        };
        if (schemas.Count > 0) body["tools"] = tools;
        using var response = await SendLocalAsync(body.ToJsonString(), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"{Endpoint.Name} answered {(int)response.StatusCode}: {Shorten(ErrorMessage(error), 200)}");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var finish = "";
        var index = 0;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var chunk = JsonDocument.Parse(line);
            var root = chunk.RootElement;
            if (root.TryGetProperty("error", out _)) throw new HttpRequestException($"{Endpoint.Name}: {Shorten(ErrorMessage(line), 200)}");
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                if (Str(message, "content") is { Length: > 0 } text) onText(text);
                if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    foreach (var call in calls.EnumerateArray())
                        if (call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
                            // Ollama sends each call whole, so each one is its own.
                            onCall(index++, Str(call, "id"), Str(function, "name"),
                                function.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object ? arguments.GetRawText() : "{}");
            }
            if (!root.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True) continue;
            finish = Str(root, "done_reason");
            SpinoUsage.Add(Endpoint.Model, Count(root, "prompt_eval_count"), Count(root, "eval_count"));
            break;
        }
        return finish;
    }

    private async Task<HttpResponseMessage> SendLocalAsync(string body, CancellationToken cancellationToken)
    {
        try { return await PostAsync().ConfigureAwait(false); }
        catch (HttpRequestException) when (StartLocalServer is not null)
        {
            // Ollama isn't running: it is started, and the request goes on.
            await StartLocalServer(cancellationToken).ConfigureAwait(false);
            return await PostAsync().ConfigureAwait(false);
        }

        async Task<HttpResponseMessage> PostAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(Endpoint.BaseUrl), "/api/chat"))
            { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The talk as Ollama takes it (a call's arguments as an object, a result under its tool's name), made to fit <paramref name="room"/>
    /// characters: Ollama would drop whole messages from the start, the person's request among them, so the oldest results are shortened
    /// here instead. The results the model hasn't read yet always stay whole.
    /// </summary>
    internal static JsonArray LocalMessages(JsonArray messages, int room)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var converted = new List<JsonObject>();
        var lastCalls = -1;
        foreach (var message in messages.OfType<JsonObject>())
        {
            var role = message["role"]?.GetValue<string>() ?? "user";
            var made = new JsonObject { ["role"] = role, ["content"] = message["content"]?.GetValue<string>() ?? "" };
            if (message["tool_calls"] is JsonArray calls)
            {
                lastCalls = converted.Count;
                var list = new JsonArray();
                foreach (var call in calls.OfType<JsonObject>())
                {
                    var name = call["function"]?["name"]?.GetValue<string>() ?? "";
                    if (call["id"]?.GetValue<string>() is { Length: > 0 } id) names[id] = name;
                    list.Add(new JsonObject { ["function"] = new JsonObject { ["name"] = name, ["arguments"] = ArgumentsOf(call["function"]?["arguments"]?.GetValue<string>()) } });
                }
                made["tool_calls"] = list;
            }
            if (role == "tool") made["tool_name"] = names.GetValueOrDefault(message["tool_call_id"]?.GetValue<string>() ?? "", "");
            converted.Add(made);
        }
        var used = converted.Sum(message => message.ToJsonString(PlainLetters).Length);
        for (var i = 0; i < lastCalls && used > room; i++)
        {
            if (converted[i]["role"]!.GetValue<string>() != "tool") continue;
            var whole = converted[i]["content"]!.GetValue<string>();
            var brief = Shorten(whole, 200);
            converted[i]["content"] = brief;
            used -= whole.Length - brief.Length;
        }
        return new JsonArray(converted.Select(message => (JsonNode)message).ToArray());
    }

    private static JsonObject ArgumentsOf(string? json)
    {
        try { return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    private static long Count(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;
}
