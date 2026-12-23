using System.Text.Json;
using Trex.Core.Connections;

namespace Trex.Core.Spino;

/// <summary>T-Rex as Spino can use it: offer it a job, start it once the person has agreed, and ask how the work is going.</summary>
public interface ISpinoTrex
{
    /// <summary>Puts the job in a new T-Rex chat for the person to see. Nothing runs.</summary>
    Task<bool> OfferAsync(string request, CancellationToken cancellationToken);

    /// <summary>Starts the job offered last. Null when it started, else why it did not.</summary>
    Task<string?> StartAsync(CancellationToken cancellationToken);

    /// <summary>What T-Rex is doing, or how its last work ended.</summary>
    Task<SpinoTrexStatus> StatusAsync(CancellationToken cancellationToken);
}

public sealed record SpinoTrexStatus(bool Working, string Title, string Result);

/// <summary>
/// Spino's tools with T-Rex added, the same for every model Spino thinks with. A job starts only after the person has spoken since it was
/// offered: the check is here and not in the model's hands, so nothing read on a page can start T-Rex by itself.
/// </summary>
public sealed class SpinoTrexTools(ISpinoTools inner, ISpinoTrex trex) : ISpinoTools
{
    public const string HandOffTool = "trex_handoff";
    public const string StatusTool = "trex_status";

    private string _offered = "";
    private volatile bool _answered;

    /// <summary>The person said something: a job offered before this may start now, if that is what they agreed to.</summary>
    public void PersonSpoke() => _answered = _offered.Length > 0;

    public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
    {
        if (tool == StatusTool)
        {
            var status = await trex.StatusAsync(cancellationToken).ConfigureAwait(false);
            return Answer(new { ok = true, working = status.Working, chat = status.Title, result = status.Result });
        }
        if (tool != HandOffTool) return await inner.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false);

        var args = arguments as JsonElement? ?? JsonSerializer.SerializeToElement(arguments);
        var start = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("start", out var flag) && flag.ValueKind == JsonValueKind.True;
        if (start && _answered && _offered.Length > 0)
        {
            if (await trex.StartAsync(cancellationToken).ConfigureAwait(false) is { } problem) return Answer(new { ok = false, error = problem });
            _offered = "";
            _answered = false;
            return Answer(new { ok = true, started = true, note = "T-Rex is working on it. trex_status says how it goes." });
        }
        var request = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("request", out var text) && text.ValueKind == JsonValueKind.String
            ? (text.GetString() ?? "").Trim() : "";
        if (request.Length > 4000) request = request[..4000];
        if (request.Length == 0) return Answer(new { ok = false, error = "Say what T-Rex should do in request." });
        if (!await trex.OfferAsync(request, cancellationToken).ConfigureAwait(false)) return Answer(new { ok = false, error = "T-Rex's window isn't open." });
        _offered = request;
        _answered = false;
        return Answer(new
        {
            ok = true, started = false,
            next = "T-Rex shows this job; nothing runs yet. Ask the person in one short question whether to start it. After their yes, call trex_handoff again with start true.",
        });
    }

    public async Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var listed = await inner.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0 || listed.Any(tool => tool.Name == HandOffTool)) return listed;
        return
        [
            .. listed,
            new McpToolDescription(HandOffTool,
                "Give a big job (code, a website, a long document, research) to T-Rex's agents. The first call shows the job in T-Rex; ask the person, and after their yes call it again with start true.",
                """{"type":"object","properties":{"request":{"type":"string","description":"The whole job, with everything the person said about it."},"start":{"type":"boolean","description":"True only after the person agreed to the job you offered."}},"required":["request"]}"""),
            new McpToolDescription(StatusTool, "Whether T-Rex is working now, on what, and how its last work ended.", """{"type":"object","properties":{}}"""),
        ];
    }

    public void Stop() => inner.Stop();

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    private static JsonElement Answer(object value) => JsonSerializer.SerializeToElement(value);
}
