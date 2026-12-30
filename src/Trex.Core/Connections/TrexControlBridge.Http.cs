using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

/// <summary>
/// The same tools served by T-Rex itself over MCP's Streamable HTTP, on this computer only (127.0.0.1, a free port, a bearer token).
/// An agent that takes an HTTP server reaches the tools with no program of its own to start: nothing depends on how it starts a
/// command, which environment it passes, or how a windowed app's standard input and output behave under it.
/// </summary>
public sealed partial class TrexControlBridge
{
    /// <summary>The variable that carries an HTTP definition's token to the agent (it puts it in the Authorization header itself).</summary>
    public const string HttpTokenVariable = "TREX_CONTROL_HTTP_TOKEN";
    internal const int MaxBody = 4 * 1024 * 1024;
    private readonly object _httpGate = new();
    private HttpListener? _http;
    private string? _httpUrl;

    /// <summary>The address agents post to, once <see cref="HttpSpec"/> has started serving (else null).</summary>
    public string? HttpUrl => _httpUrl;

    /// <summary>
    /// <paramref name="relaySpec"/> (this bridge's window definition or a lease) as an HTTP server: the same token, the same tools, the same
    /// request context. Null when no local port could be opened; the relay definition still works then.
    /// </summary>
    public McpServerSpec? HttpSpec(McpServerSpec relaySpec)
    {
        if (relaySpec.SecretEnvironment.GetValueOrDefault(TokenVariable) is not { Length: > 0 } token || Start() is not { } url) return null;
        return new McpServerSpec(relaySpec.Name, "", [], new Dictionary<string, string> { [HttpTokenVariable] = token }, url, HttpTokenVariable)
            { ToolsPreApproved = relaySpec.ToolsPreApproved };
    }

    private string? Start()
    {
        lock (_httpGate)
        {
            if (_httpUrl is not null) return _httpUrl;
            if (_disposed != 0) return null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var port = FreePort();
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                try { listener.Start(); }
                catch (Exception ex) when (ex is HttpListenerException or InvalidOperationException or PlatformNotSupportedException) { listener.Close(); continue; }
                _http = listener;
                _httpUrl = $"http://127.0.0.1:{port}/mcp";
                Runtime.Background.FireAndLog(() => ListenAsync(listener), "control_bridge_http");
                return _httpUrl;
            }
            return null;
        }
    }

    internal static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    private async Task ListenAsync(HttpListener listener)
    {
        while (!_stop.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            Runtime.Background.FireAndLog(() => ServeHttpAsync(context), "control_bridge_http_request");
        }
    }

    private async Task ServeHttpAsync(HttpListenerContext http)
    {
        var request = http.Request;
        var response = http.Response;
        var methods = "";
        try
        {
            await AnswerHttpAsync(request, response, names => methods = names).ConfigureAwait(false);
        }
        finally
        {
            // What each agent sent (never a token or an argument), so a check can show why one didn't get the tools.
            var agent = request.UserAgent is { Length: > 0 } ua ? ua.Length > 60 ? ua[..60] : ua : "-";
            RelayLog($"http {request.HttpMethod} {request.Url?.AbsolutePath} -> {response.StatusCode}" + (methods.Length > 0 ? " " + methods : "")
                + " from " + agent + (request.Headers["Accept"] is { Length: > 0 } accept ? " accept=" + accept : ""));
        }
    }

    private async Task AnswerHttpAsync(HttpListenerRequest request, HttpListenerResponse response, Action<string> methodsSeen)
    {
        try
        {
            // Only this computer's own address, so a web page can't reach the tools through a name that points here (DNS rebinding);
            // a browser's cross-site request carries an Origin, and agents send none or a local one.
            var host = request.Headers["Host"] ?? "";
            var origin = request.Headers["Origin"];
            if (request.Url?.AbsolutePath != "/mcp") { Status(response, 404); return; }
            if (!IsLocalHost(host) || origin is { Length: > 0 } && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && IsLocalHost(o.Authority)))
            { Status(response, 403); return; }
            var presented = request.Headers["Authorization"] is { } header && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
            var (authorized, context, openOnly) = Authorize(presented);
            if (!authorized)
            {
                Audited?.Invoke("connection", "refused: missing or wrong control token (HTTP)", false);
                response.AddHeader("WWW-Authenticate", "Bearer");
                Status(response, 401);
                return;
            }
            // Every answer comes back in the response to its request (JSON), so there is no event stream to open and nothing to end.
            if (request.HttpMethod != "POST") { response.AddHeader("Allow", "POST"); Status(response, 405); return; }
            if (request.ContentLength64 > MaxBody) { Status(response, 413); return; }
            string body;
            using (var reader = new StreamReader(request.InputStream, Encoding.UTF8)) body = await ReadBoundedAsync(reader).ConfigureAwait(false);

            List<string> lines;
            bool batch;
            try
            {
                using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 });
                batch = document.RootElement.ValueKind == JsonValueKind.Array;
                var messages = (batch ? document.RootElement.EnumerateArray() : Enumerable.Repeat(document.RootElement, 1)).ToList();
                lines = messages.Select(element => JsonSerializer.Serialize(element)).ToList();
                methodsSeen(string.Join(",", messages.Select(element => element.ValueKind == JsonValueKind.Object && element.TryGetProperty("method", out var name)
                    && name.ValueKind == JsonValueKind.String ? name.GetString() : "reply")));
                if (messages.Any(element => element.ValueKind == JsonValueKind.Object && element.TryGetProperty("method", out var method)
                    && method.ValueKind == JsonValueKind.String && method.GetString() == "initialize")) Connected?.Invoke();
            }
            catch (JsonException) { await Json(response, 400, """{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error"}}""").ConfigureAwait(false); return; }

            var output = new StringWriter { NewLine = "\n" };
            await MemoryMcpServer.RunAsync(new StringReader(string.Join("\n", lines) + "\n"), output, ServerName, Offered(openOnly).Select(tool => tool.Definition),
                (name, arguments, token) => CallOfferedAsync(name, arguments, context, openOnly, token), null, _stop.Token).ConfigureAwait(false);
            var answers = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Notifications and responses alone get no answer of their own.
            if (answers.Length == 0) { Status(response, 202); return; }
            await Json(response, 200, batch ? "[" + string.Join(",", answers) + "]" : answers[0]).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            try { Status(response, 500); } catch (Exception inner) when (inner is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    internal static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var buffer = new char[8192];
        var text = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length > MaxBody) throw new InvalidOperationException("The MCP request is too large.");
        }
        return text.ToString();
    }

    internal static bool IsLocalHost(string authority)
    {
        var name = authority.StartsWith('[') ? authority[..(authority.IndexOf(']') + 1)] : authority.Split(':')[0];
        return name is "127.0.0.1" or "localhost" or "[::1]";
    }

    internal static void Status(HttpListenerResponse response, int code)
    {
        response.StatusCode = code;
        response.ContentLength64 = 0;
        response.Close();
    }

    internal static async Task Json(HttpListenerResponse response, int code, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = code;
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.Close();
    }

    private void StopHttp()
    {
        lock (_httpGate)
        {
            try { _http?.Close(); } catch (ObjectDisposedException) { }
            _http = null;
            _httpUrl = null;
        }
    }
}
