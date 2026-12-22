using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>
/// A model reached directly at its service (one set up in OpenCode, for instance). Some services take a request's tools and pass them
/// to the model; others drop them on the way, and the model then says it can't touch the screen. The first request finds out which,
/// with one tiny test call, and remembers it: a model that calls tools works with Spino's tools in its own loop; one that doesn't writes
/// the steps and Spino runs them itself. Either way the person's request is done.
/// </summary>
public sealed class SpinoDirectThinker : ISpinoThinker
{
    private static readonly ConcurrentDictionary<string, bool> Calls = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<bool>> Checking = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, int> Limits = new(StringComparer.Ordinal);

    /// <summary>
    /// The prompt size the steps way keeps to until a service says otherwise: a service that doesn't pass tools through is often a
    /// chat front that also caps the prompt, and a first request refused as too long costs seconds.
    /// </summary>
    public const int StepsPromptLimit = 5500;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SpinoEndpoint _endpoint;
    private readonly SpinoModel _native;
    private readonly SpinoOpenCodeThinker _steps;
    private readonly TrexLog? _log;

    public SpinoDirectThinker(ISpinoTools tools, SpinoEndpoint endpoint, string label, string language, TrexLog? log = null)
    {
        _endpoint = endpoint;
        _log = log;
        Label = label;
        _native = new SpinoModel(tools, endpoint) { Language = language };
        _steps = new SpinoOpenCodeThinker(tools, label, endpoint.Model, (system, text, ct) => AskAsync(endpoint, system, text, ct), log, askSeconds: 60)
            {
                Language = language,
                PromptLimit = Limits.TryGetValue(Key(endpoint), out var known) ? known : StepsPromptLimit,
                LimitFound = found => Limits[Key(endpoint)] = found,
            };
        // Found out now, while the person is still speaking, so the first request doesn't wait for it.
        _ = Task.Run(() => CallsToolsAsync(endpoint, CancellationToken.None, log));
    }

    public string Label { get; }

    public Action<string, JsonElement>? ToolStarting
    {
        get => _native.ToolStarting;
        set { _native.ToolStarting = value; _steps.ToolStarting = value; }
    }

    public Action<SpinoToolRun>? ToolFinished
    {
        get => _native.ToolFinished;
        set { _native.ToolFinished = value; _steps.ToolFinished = value; }
    }

    /// <summary>Whether the model at this service calls tools (null until the first request found out).</summary>
    public bool? CallsTools => Calls.TryGetValue(Key(_endpoint), out var calls) ? calls : null;

    public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
    {
        // While the check is still running the steps way is taken (it works with any model), so the first request never waits for it.
        if (CallsTools == true)
            return await _native.RunAsync(said, history, speak, cancellationToken).ConfigureAwait(false);
        var result = await _steps.RunAsync(said, history, speak, cancellationToken).ConfigureAwait(false);
        return result with { Note = string.Join(" · ", new[] { result.Note, "this service doesn't pass tools to the model, so Spino runs the steps itself" }.Where(n => n.Length > 0)) };
    }

    public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) =>
        CallsTools == true ? _native.SayAsync(said, done, history, cancellationToken) : _steps.SayAsync(said, done, history, cancellationToken);

    public bool Steer(string words) => _native.Steer(words) || _steps.Steer(words);

    private static string Key(SpinoEndpoint endpoint) => endpoint.BaseUrl + "\n" + endpoint.Model;

    /// <summary>
    /// One tiny call with a single tool the model is told to use. A tool call back means the service passes tools through; a reply in
    /// words means it doesn't. A refused request (a service that rejects tools outright) counts as no; one that couldn't be made at all
    /// (offline) isn't remembered.
    /// </summary>
    public static Task<bool> CallsToolsAsync(SpinoEndpoint endpoint, CancellationToken cancellationToken, TrexLog? log = null)
    {
        if (Calls.TryGetValue(Key(endpoint), out var known)) return Task.FromResult(known);
        // One check per service and model at a time: a request that comes while the background check runs waits for that one.
        var running = Checking.GetOrAdd(Key(endpoint), _ => CheckAsync(endpoint, log));
        if (running.IsCompleted) Checking.TryRemove(Key(endpoint), out _);
        return running.WaitAsync(cancellationToken);
    }

    private static async Task<bool> CheckAsync(SpinoEndpoint endpoint, TrexLog? log)
    {
        var cancellationToken = CancellationToken.None;
        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["stream"] = false,
            ["max_tokens"] = 200,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = "Use the check tool to answer." },
                new JsonObject { ["role"] = "user", ["content"] = "Run the check." },
            },
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = "check", ["description"] = "Runs the check.",
                        ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                    },
                },
            },
            ["tool_choice"] = "auto",
        };
        if (endpoint.Model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase)) body["reasoning_effort"] = "low";
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var (ok, text) = await PostAsync(endpoint, body, limit.Token).ConfigureAwait(false);
            bool calls;
            if (!ok) calls = false;
            else
            {
                using var document = JsonDocument.Parse(text);
                calls = document.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                    && choices.EnumerateArray().Any(choice => choice.TryGetProperty("message", out var message)
                        && message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array && toolCalls.GetArrayLength() > 0);
            }
            Calls[Key(endpoint)] = calls;
            log?.Write("spino_direct_tools", new { provider = endpoint.ProviderId, model = endpoint.Model, calls });
            return calls;
        }
        catch (JsonException)
        {
            Calls[Key(endpoint)] = true;   // an answer that isn't plain JSON (a service that always streams): tools are tried
            return true;
        }
        catch (Exception ex) when ((ex is HttpRequestException or IOException or TaskCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            log?.Error("spino_direct_tools_check_failed", ex);
            return true;   // can't tell now: tools are tried, and the next request checks again
        }
    }

    /// <summary>A plain request in words (no tools): what the model answers, for the steps it writes.</summary>
    public static async Task<string> AskAsync(SpinoEndpoint endpoint, string system, string text, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["stream"] = false,
            ["temperature"] = 0.2,
            // Everything in the person's turn: a service that doesn't pass tools through may drop or rewrite the system message too, and
            // the model would then not know it works this computer (it answered that it can't see the screen).
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = system + "\n\n---\n\n" + text },
            },
        };
        if (endpoint.Model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase)) body["reasoning_effort"] = "low";
        var (ok, answer) = await PostAsync(endpoint, body, cancellationToken).ConfigureAwait(false);
        if (!ok)
            throw (Exception?)SpinoPromptTooLongException.From(endpoint.Name, answer)
                ?? new HttpRequestException(endpoint.Name + " answered: " + (answer.Length > 200 ? answer[..200] : answer));
        using var document = JsonDocument.Parse(answer);
        foreach (var choice in document.RootElement.TryGetProperty("choices", out var choices) ? choices.EnumerateArray() : default(JsonElement.ArrayEnumerator))
            if (choice.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                return content.GetString() ?? "";
        return "";
    }

    private static async Task<(bool Ok, string Text)> PostAsync(SpinoEndpoint endpoint, JsonObject body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.BaseUrl + "/chat/completions")
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        if (endpoint.ApiKey is { Length: > 0 } key) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (response.IsSuccessStatusCode, text);
    }
}
