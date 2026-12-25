using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Core.Spino;

/// <summary>A picture in a tool's result: a model that sees gets it as a picture, everything else gets the result without it.</summary>
public static class SpinoPicture
{
    /// <summary>The result without its picture's data, which is no use as text and would fill a model's memory.</summary>
    public static JsonElement Without(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("picture", out _)) return result;
        var bare = JsonNode.Parse(result.GetRawText())!.AsObject();
        bare.Remove("picture");
        return JsonSerializer.SerializeToElement(bare);
    }

    /// <summary>The picture itself, or null.</summary>
    public static (string Data, string Mime)? Of(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty("picture", out var picture) && picture.ValueKind == JsonValueKind.Object
        && picture.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String
        && picture.TryGetProperty("mime", out var mime) && mime.ValueKind == JsonValueKind.String ? (data.GetString()!, mime.GetString()!) : null;
}

/// <summary>
/// The tools the person connected to T-Rex (MCP servers), for Spino too. A server starts when it is first used and ends when it has been
/// idle, so none runs for nothing. The person agrees once to each server (until T-Rex closes); a call that sends, deletes or pays waits for
/// their yes every time, for exactly that call. T-Rex's own permission switches hold as they do for its agents.
/// </summary>
public sealed class SpinoConnectedTools(ISpinoTools inner, Func<IReadOnlyList<McpServerSpec>> servers, Func<PermissionSettings> permissions,
    Func<McpServerSpec, CancellationToken, Task<McpSession>> open) : ISpinoTools
{
    public const string ListTool = "connected_tools";
    public const string CallTool = "connected_call";
    private const int LongestText = 12000;

    private readonly SpinoConsent _consent = new();
    private readonly ConcurrentDictionary<string, Line> _lines = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _agreed = new(StringComparer.Ordinal);

    /// <summary>How long a server nobody uses stays open.</summary>
    internal TimeSpan IdleLimit { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>One server that is open; its calls go one after another.</summary>
    private sealed class Line { public SemaphoreSlim Gate { get; } = new(1, 1); public McpSession? Session; public long Used; }

    /// <summary>The usual way: the servers that are installed and turned on in T-Rex, with its own permission switches.</summary>
    public static SpinoConnectedTools For(ISpinoTools inner, TrexCore core) => new(inner, () =>
        {
            var active = core.Skills.ForRequest(null);
            return [.. active.McpServers, .. active.NeedApproval.Select(waiting => core.Skills.SpecFor(waiting.Skill)).OfType<McpServerSpec>()];
        }, () => core.Settings.Permissions, (spec, token) => McpSession.OpenAsync(core.Platform, core.Runner, spec, token, keepPrograms: true));

    public void PersonSpoke() => _consent.PersonSpoke();

    private IReadOnlyList<McpServerSpec> Servers() => permissions().McpTools
        ? servers().Where(server => McpCallPolicy.ReservedNameProblem(server.Name) is null).DistinctBy(server => server.Name, StringComparer.OrdinalIgnoreCase).ToList() : [];

    public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
    {
        if (tool is not (ListTool or CallTool)) return await inner.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        var args = arguments as JsonElement? ?? JsonSerializer.SerializeToElement(arguments);
        string Text(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
        var all = Servers();
        if (all.Count == 0)
            return Fail(permissions().McpTools ? "Nothing is connected to T-Rex yet: the person adds services in T-Rex's Connections." : "Connected tools are turned off in T-Rex's Permissions.");
        var wanted = Text("server");
        if (tool == ListTool && wanted.Length == 0) return Answer(new { ok = true, servers = all.Select(server => server.Name), next = "Call again with a server for its tools." });
        if (all.FirstOrDefault(server => server.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is not { } spec)
            return Fail($"'{wanted}' isn't connected. Connected: " + string.Join(", ", all.Select(server => server.Name)));

        var identity = McpCallPolicy.Fingerprint(spec);
        if (!_agreed.ContainsKey(identity))
        {
            if (!_consent.Take(identity))
                return Ask(identity, $"Spino hasn't used {spec.Name} yet. Ask the person in one short question whether it may; it then works with it freely and still asks before anything is sent, deleted or paid. After their yes, call this again as it is.");
            _agreed[identity] = 0;
        }
        var line = _lines.GetOrAdd(identity, _ => new Line());
        await line.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            line.Used = Environment.TickCount64;
            var session = line.Session ??= await open(spec, cancellationToken).ConfigureAwait(false);
            if (tool == ListTool) return Listed(session, Text("find"), Text("tool"));
            return await RunAsync(session, spec, Text("tool"), args, cancellationToken).ConfigureAwait(false);
        }
        catch (McpToolFailedException ex) { return Fail(ex.Reason.Length > 0 ? Short(ex.Reason, 1500) : Short(ex.Message, 1500)); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or JsonException or KeyNotFoundException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            // Whatever was left unfinished on the line would be taken for the next call's answer: the next one starts afresh.
            if (line.Session is { } broken) { line.Session = null; await broken.DisposeAsync().ConfigureAwait(false); }
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            return Fail($"{spec.Name} didn't answer: " + (ex is OperationCanceledException ? "it took too long." : Short(Redactor.Redact(ex.Message), 400)));
        }
        finally
        {
            line.Used = Environment.TickCount64;
            line.Gate.Release();
            _ = CloseWhenIdleAsync(line);
        }
    }

    private async Task<JsonElement> RunAsync(McpSession session, McpServerSpec spec, string name, JsonElement args, CancellationToken cancellationToken)
    {
        if (session.Tools.FirstOrDefault(tool => tool.Name == name) is not { } known)
            return Fail($"{spec.Name} has no tool '{name}'. Its tools: " + Short(string.Join(", ", session.Tools.Select(tool => tool.Name)), 1500));
        var given = args.TryGetProperty("arguments", out var supplied) ? supplied : default;
        // Some models write the arguments as text.
        if (given.ValueKind == JsonValueKind.String)
            try { given = JsonSerializer.Deserialize<JsonElement>(given.GetString()!); } catch (JsonException) { return Fail("arguments must be an object."); }
        if (given.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) given = JsonSerializer.SerializeToElement(new { });
        if (given.ValueKind != JsonValueKind.Object) return Fail("arguments must be an object.");

        var call = McpCallPolicy.Request(spec, name, given, known.DeclaresDestructive);
        var effect = Effect(call.Hint, name, given);
        var switches = McpCallPolicy.EffectSwitch(effect, permissions());
        if (switches.Refused) return Fail(switches.Note);
        if (effect != McpEffectHint.Unknown || switches.OverridesASwitch)
        {
            if (!call.Approvable) return Fail("That is too long for the person to agree to in one go. Do it in smaller parts.");
            var exact = call.ServerFingerprint + "\n" + name + "\n" + call.ArgumentsDigest;
            if (!_consent.Take(exact))
                return Ask(exact, "Nothing was done yet: this may send, delete, change or pay something. Tell the person exactly what it will do and to whom or what, and ask. After their yes, call this again with the very same arguments.", call.ExactAction);
        }
        var reply = JsonSerializer.Deserialize<JsonElement>(await session.CallAsync(name, given, cancellationToken).ConfigureAwait(false));
        return Said(reply);
    }

    /// <summary>
    /// What a call may do. A tool that runs whatever it is given (code, SQL, a command) says nothing with its name, so there what it was given
    /// is looked at too. It can only raise the question.
    /// </summary>
    internal static McpEffectHint Effect(McpEffectHint named, string tool, JsonElement arguments)
    {
        if (named != McpEffectHint.Unknown) return named;
        if (!McpCallPolicy.Words(tool).Any(word => word is "execute" or "exec" or "run" or "eval" or "evaluate" or "sql" or "query" or "shell" or "command" or "script" or "code" or "request" or "api" or "call"))
            return named;
        return Values(arguments).SelectMany(text => System.Text.RegularExpressions.Regex.Split(text, @"[^\p{L}]+")).Where(word => word.Length is > 1 and < 40).Distinct()
            .Select(word => McpCallPolicy.Hint(word)).FirstOrDefault(hint => hint != McpEffectHint.Unknown);

        static IEnumerable<string> Values(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Object => value.EnumerateObject().SelectMany(property => Values(property.Value)),
            JsonValueKind.Array => value.EnumerateArray().SelectMany(Values),
            _ => [],
        };
    }

    /// <summary>A server's answer as Spino's tools answer: its text, and its first picture.</summary>
    private static JsonElement Said(JsonElement reply)
    {
        var answer = new JsonObject { ["ok"] = true };
        if (!reply.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object) return JsonSerializer.SerializeToElement(answer);
        var text = new List<string>();
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray().Where(block => block.ValueKind == JsonValueKind.Object))
            {
                string Part(string name) => block.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                switch (Part("type"))
                {
                    case "text": text.Add(Part("text")); break;
                    case "image" when !answer.ContainsKey("picture") && Part("data").Length is > 0 and < 4_000_000:
                        answer["picture"] = new JsonObject { ["mime"] = Part("mimeType"), ["data"] = Part("data") };
                        break;
                    case "resource_link": text.Add(Part("name") + " " + Part("uri")); break;
                    case "resource" when block.TryGetProperty("resource", out var resource) && resource.ValueKind == JsonValueKind.Object
                        && resource.TryGetProperty("text", out var written) && written.ValueKind == JsonValueKind.String: text.Add(written.GetString()!); break;
                }
            }
        if (text.Count == 0 && result.TryGetProperty("structuredContent", out var structured)) text.Add(structured.GetRawText());
        if (text.Count > 0) answer["result"] = Short(string.Join("\n", text), LongestText);
        return JsonSerializer.SerializeToElement(answer);
    }

    private static JsonElement Listed(McpSession session, string find, string one)
    {
        if (one.Length > 0 && session.Tools.FirstOrDefault(tool => tool.Name == one) is { } whole)
            return Answer(new { ok = true, tool = whole.Name, description = Short(whole.Description, 3000), arguments = Short(whole.InputSchema, 6000) });
        var fit = session.Tools.Where(tool => find.Length == 0 || find.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(word => (tool.Name + " " + tool.Description).Contains(word, StringComparison.OrdinalIgnoreCase))).ToList();
        if (fit.Count == 0) fit = session.Tools.ToList();
        return Answer(new
        {
            ok = true,
            tools = fit.Take(60).Select(tool => new { name = tool.Name, does = Short(tool.Description.ReplaceLineEndings(" "), fit.Count > 20 ? 110 : 260), arguments = Takes(tool.InputSchema) }),
            more = fit.Count > 60 ? $"{fit.Count - 60} more: narrow them with find." : null,
            next = "connected_call runs one. For a tool's full arguments call connected_tools with its name in tool.",
        });
    }

    /// <summary>A tool's arguments in one line; * marks the ones it must have.</summary>
    private static string Takes(string schema)
    {
        try
        {
            if (JsonNode.Parse(schema) is not JsonObject whole || whole["properties"] is not JsonObject properties) return "";
            var must = (whole["required"] as JsonArray)?.Select(name => name?.ToString()).ToHashSet() ?? [];
            return Short(string.Join(", ", properties.Select(pair => pair.Key + (must.Contains(pair.Key) ? "*" : "")
                + ":" + ((pair.Value as JsonObject)?["enum"] is JsonArray choices ? string.Join("|", choices.Take(12)) : (pair.Value as JsonObject)?["type"]?.ToString() ?? "any"))), 600);
        }
        catch (JsonException) { return ""; }
    }

    private async Task CloseWhenIdleAsync(Line line)
    {
        await Task.Delay(IdleLimit).ConfigureAwait(false);
        await line.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (line.Session is not { } session || Environment.TickCount64 - line.Used < IdleLimit.TotalMilliseconds * 0.95) return;
            line.Session = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }
        finally { line.Gate.Release(); }
    }

    public async Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var listed = await inner.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0 || listed.Any(tool => tool.Name == ListTool)) return listed;
        return
        [
            .. listed,
            new McpToolDescription(ListTool,
                "The services the person connected to T-Rex (MCP servers: a design, picture, mail, notes or 3D service…). No arguments: their names. server: its tools, find narrows them, tool gives one in full.",
                """{"type":"object","properties":{"server":{"type":"string"},"find":{"type":"string"},"tool":{"type":"string"}}}"""),
            new McpToolDescription(CallTool,
                "Run one tool of a connected service. Quicker and surer than its website or app. What sends, deletes or pays comes back first for the person's yes.",
                """{"type":"object","properties":{"server":{"type":"string"},"tool":{"type":"string"},"arguments":{"type":"object"}},"required":["server","tool"]}"""),
        ];
    }

    public void Stop() => inner.Stop();

    public async ValueTask DisposeAsync()
    {
        foreach (var line in _lines.Values)
            if (Interlocked.Exchange(ref line.Session, null) is { } session) await session.DisposeAsync().ConfigureAwait(false);
        await inner.DisposeAsync().ConfigureAwait(false);
    }

    private JsonElement Ask(string what, string next, string? action = null)
    {
        _consent.Ask(what);
        return Answer(new { ok = false, needs_yes = true, action, next });
    }

    private static string Short(string text, int limit) => text.Length <= limit ? text : text[..limit] + "…";
    private static JsonElement Fail(string error) => Answer(new { ok = false, error });
    private static JsonElement Answer(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
}
