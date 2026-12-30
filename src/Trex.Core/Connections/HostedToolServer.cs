using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;

namespace Trex.Core.Connections;

/// <summary>One tool an agent sees as its own while T-Rex answers every call to it. <paramref name="Name"/> is the name the caller gave it.</summary>
internal sealed record HostedTool(string Server, string Name, string Description, string InputSchema);

/// <summary>What a hosted call gives back: the MCP "content" blocks, and whether the call failed.</summary>
internal sealed record HostedAnswer(IReadOnlyList<object> Content, bool Failed)
{
    public static HostedAnswer Say(string text, bool failed = false) => new([new { type = "text", text }], failed);
}

/// <summary>
/// Connected tools served to one agent run over MCP on this computer only (127.0.0.1, a free port, a bearer token made for this run). The
/// agent calls them like any tool of its own and waits for the answer inside the call, a question to the person included, so nothing it has
/// done so far is lost. A waiting call sends a sign of life, because agents give up on a call that stays silent.
/// </summary>
internal sealed partial class HostedToolServer : IAsyncDisposable
{
    private const string TokenVariable = "TREX_HOSTED_TOOLS_TOKEN";
    private readonly string _token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private readonly Dictionary<string, Dictionary<string, HostedTool>> _servers = new(StringComparer.Ordinal);
    private readonly Func<HostedTool, JsonElement, CancellationToken, Task<HostedAnswer>> _call;
    private readonly CancellationTokenSource _stop;
    private readonly HttpListener _http;
    private readonly TimeSpan _beat;
    private int _disposed;

    /// <summary>The definitions to hand to the agent, one per connected server so each keeps its own name.</summary>
    public IReadOnlyList<McpServerSpec> Specs { get; }

    private HostedToolServer(HttpListener http, int port, IEnumerable<HostedTool> tools,
        Func<HostedTool, JsonElement, CancellationToken, Task<HostedAnswer>> call, TimeSpan beat, CancellationToken token)
    {
        (_http, _call, _beat) = (http, call, beat);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        foreach (var group in tools.GroupBy(tool => tool.Server, StringComparer.Ordinal))
        {
            var named = _servers[Unique(ServerNameFor(group.Key), _servers.ContainsKey)] = new(StringComparer.Ordinal);
            foreach (var tool in group) named[Unique(Unsafe().Replace(tool.Name, "_"), named.ContainsKey)] = tool;
        }
        Specs = _servers.Keys.Select(name => new McpServerSpec(name, "", [], new Dictionary<string, string> { [TokenVariable] = _token },
            $"http://127.0.0.1:{port}/{name}", TokenVariable) { ToolsPreApproved = true }).ToList();
        Runtime.Background.FireAndLog(ListenAsync, "hosted_tools_http");
    }

    /// <summary>Null when no local port could be opened; the caller then offers the tools another way.</summary>
    public static HostedToolServer? Start(IEnumerable<HostedTool> tools, Func<HostedTool, JsonElement, CancellationToken, Task<HostedAnswer>> call,
        CancellationToken token, TimeSpan? beat = null)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var port = TrexControlBridge.FreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { listener.Start(); }
            catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException or PlatformNotSupportedException) { listener.Close(); continue; }
            return new(listener, port, tools, call, beat ?? TimeSpan.FromSeconds(15), token);
        }
        return null;
    }

    /// <summary>A name every agent accepts, and never one the person already uses in the agent's own setup, where the two definitions would mix.</summary>
    internal static string ServerNameFor(string name)
    {
        var safe = Unsafe().Replace(name, "_");
        return safe.StartsWith("trex", StringComparison.OrdinalIgnoreCase) ? safe : "trex_" + safe;
    }

    private static string Unique(string name, Func<string, bool> taken)
    {
        var free = name;
        for (var number = 2; taken(free); number++) free = name + "_" + number;
        return free;
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested && _http.IsListening)
        {
            HttpListenerContext context;
            try { context = await _http.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            Runtime.Background.FireAndLog(() => ServeAsync(context), "hosted_tools_request");
        }
    }

    private async Task ServeAsync(HttpListenerContext http)
    {
        var (request, response) = (http.Request, http.Response);
        try
        {
            // The same three checks as T-Rex's control server: this computer's own address, no web page's request, this run's token.
            var origin = request.Headers["Origin"];
            if (!_servers.TryGetValue((request.Url?.AbsolutePath ?? "").Trim('/'), out var tools)) { TrexControlBridge.Status(response, 404); return; }
            if (!TrexControlBridge.IsLocalHost(request.Headers["Host"] ?? "")
                || origin is { Length: > 0 } && !(Uri.TryCreate(origin, UriKind.Absolute, out var from) && TrexControlBridge.IsLocalHost(from.Authority)))
            { TrexControlBridge.Status(response, 403); return; }
            var presented = request.Headers["Authorization"] is { } header && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(_token)))
            { response.AddHeader("WWW-Authenticate", "Bearer"); TrexControlBridge.Status(response, 401); return; }
            if (request.HttpMethod != "POST") { response.AddHeader("Allow", "POST"); TrexControlBridge.Status(response, 405); return; }
            if (request.ContentLength64 > TrexControlBridge.MaxBody) { TrexControlBridge.Status(response, 413); return; }
            string body;
            using (var reader = new StreamReader(request.InputStream, Encoding.UTF8)) body = await TrexControlBridge.ReadBoundedAsync(reader).ConfigureAwait(false);
            await AnswerAsync(body, tools, response, request.Headers["Accept"]?.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase) == true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            try { response.Abort(); } catch (Exception inner) when (inner is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    private async Task AnswerAsync(string body, Dictionary<string, HostedTool> tools, HttpListenerResponse response, bool streams)
    {
        JsonElement message;
        try { using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 }); message = document.RootElement.Clone(); }
        catch (JsonException) { await SendAsync(response, null, error: (-32700, "Parse error")).ConfigureAwait(false); return; }
        var method = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("method", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
        // A notification or a reply asks for nothing back.
        if (method is null || !message.TryGetProperty("id", out var id)) { TrexControlBridge.Status(response, 202); return; }
        var parameters = message.TryGetProperty("params", out var given) && given.ValueKind == JsonValueKind.Object ? given : JsonSerializer.SerializeToElement(new { });
        switch (method)
        {
            case "initialize":
                var asked = parameters.TryGetProperty("protocolVersion", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null;
                await SendAsync(response, id, new { protocolVersion = asked is "2025-03-26" or "2025-06-18" ? asked : "2025-03-26",
                    capabilities = new { tools = new { listChanged = false } }, serverInfo = new { name = "trex", version = TrexInfo.Version } }).ConfigureAwait(false);
                return;
            case "ping": await SendAsync(response, id, new { }).ConfigureAwait(false); return;
            case "tools/list":
                await SendAsync(response, id, new { tools = tools.Select(tool => new { name = tool.Key, description = tool.Value.Description, inputSchema = Schema(tool.Value.InputSchema) }) }).ConfigureAwait(false);
                return;
            case "tools/call": break;
            default: await SendAsync(response, id, error: (-32601, "Method not found")).ConfigureAwait(false); return;
        }

        var name = parameters.TryGetProperty("name", out var called) && called.ValueKind == JsonValueKind.String ? called.GetString() ?? "" : "";
        if (!tools.TryGetValue(name, out var tool)) { await SendAsync(response, id, error: (-32602, "Unknown tool: " + name)).ConfigureAwait(false); return; }
        var arguments = parameters.TryGetProperty("arguments", out var supplied) && supplied.ValueKind == JsonValueKind.Object ? supplied : JsonSerializer.SerializeToElement(new { });
        using var life = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var working = RunAsync(tool, arguments, life.Token);
        if (!streams) { var plain = await working.ConfigureAwait(false); await SendAsync(response, id, Result(plain)).ConfigureAwait(false); return; }

        // As an event stream the headers go at once and a waiting call keeps showing it is alive. An agent that stopped listening ends the call,
        // so a question it no longer waits for does not stay on the person's screen.
        response.ContentType = "text/event-stream";
        response.SendChunked = true;
        var progress = parameters.TryGetProperty("_meta", out var meta) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("progressToken", out var token) ? token : (JsonElement?)null;
        try
        {
            await WriteAsync(response, ": working\n\n").ConfigureAwait(false);
            for (var beat = 1; await Task.WhenAny(working, Task.Delay(_beat, life.Token)).ConfigureAwait(false) != working; beat++)
            {
                life.Token.ThrowIfCancellationRequested();
                await WriteAsync(response, progress is { } key
                    ? Event(new { jsonrpc = "2.0", method = "notifications/progress", @params = new { progressToken = key, progress = beat } })
                    : ": working\n\n").ConfigureAwait(false);
            }
            await WriteAsync(response, Event(new { jsonrpc = "2.0", id, result = Result(await working.ConfigureAwait(false)) })).ConfigureAwait(false);
            response.Close();
        }
        catch
        {
            await life.CancelAsync().ConfigureAwait(false);
            try { await working.ConfigureAwait(false); } catch (OperationCanceledException) { }
            throw;
        }
    }

    private async Task<HostedAnswer> RunAsync(HostedTool tool, JsonElement arguments, CancellationToken token)
    {
        try { return await _call(tool, arguments, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return HostedAnswer.Say(Runtime.Redactor.Redact(ex.Message), failed: true); }
    }

    private static object Result(HostedAnswer answer) => new { content = answer.Content, isError = answer.Failed };
    private static string Event(object message) => "event: message\ndata: " + JsonSerializer.Serialize(message) + "\n\n";

    private static async Task WriteAsync(HttpListenerResponse response, string text)
    {
        await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
        await response.OutputStream.FlushAsync().ConfigureAwait(false);
    }

    private static Task SendAsync(HttpListenerResponse response, JsonElement? id, object? result = null, (int Code, string Message)? error = null) =>
        TrexControlBridge.Json(response, 200, error is { } problem
            ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code = problem.Code, message = problem.Message } })
            : JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }));

    private static JsonElement Schema(string schema)
    {
        try
        {
            using var document = JsonDocument.Parse(schema);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document.RootElement.Clone();
        }
        catch (JsonException) { }
        return JsonSerializer.SerializeToElement(new { type = "object" });
    }

    [GeneratedRegex("[^a-zA-Z0-9_-]")] private static partial Regex Unsafe();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        try { _http.Close(); } catch (ObjectDisposedException) { }
    }
}
