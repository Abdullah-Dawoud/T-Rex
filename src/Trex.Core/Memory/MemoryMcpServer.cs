using System.Text;
using System.Text.Json;

namespace Trex.Core.Memory;

/// <summary>On-demand newline-delimited stdio transport. No port, background service or host agent configuration.</summary>
public static class MemoryMcpServer
{
    private static readonly JsonSerializerOptions Wire = new(Json.Compact) { PropertyNamingPolicy = null };
    public static Task RunAsync(TextReader input, TextWriter output, MemoryTools tools, CancellationToken token) =>
        RunAsync(input, output, "trex-memory", tools.Names.Select(MemoryTools.Description),
            async (name, args, ct) => await tools.CallAsync(name, args, ct).ConfigureAwait(false), tools.ReportClient, token);

    internal static async Task RunAsync(TextReader input, TextWriter output, string server, IEnumerable<object> tools,
        Func<string, JsonElement, CancellationToken, Task<object?>> call, Action<string, string>? reportClient, CancellationToken token)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) break;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length >= 65536) throw new InvalidOperationException("MCP message exceeds 64 KiB.");
                    line.Append(buffer[i]);
                    continue;
                }
                await ProcessAsync(line.ToString(), output, server, tools, call, reportClient, token).ConfigureAwait(false);
                line.Clear();
            }
        }
        if (line.Length > 0) await ProcessAsync(line.ToString(), output, server, tools, call, reportClient, token).ConfigureAwait(false);
    }

    private static async Task ProcessAsync(string line, TextWriter output, string server, IEnumerable<object> tools,
        Func<string, JsonElement, CancellationToken, Task<object?>> call, Action<string, string>? reportClient, CancellationToken token)
    {
        JsonElement? id = null;
        object response;
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0") throw new ArgumentException("Invalid JSON-RPC request.");
            if (!root.TryGetProperty("id", out var requestId)) return;
            id = requestId.Clone();
            var method = root.GetProperty("method").GetString();
            var parameters = root.TryGetProperty("params", out var p) ? p : JsonSerializer.SerializeToElement(new { });
            object result;
            switch (method)
            {
                case "initialize":
                    if (parameters.TryGetProperty("clientInfo", out var client) && client.ValueKind == JsonValueKind.Object)
                        reportClient?.Invoke(client.TryGetProperty("name", out var cn) && cn.ValueKind == JsonValueKind.String ? cn.GetString() ?? "unknown" : "unknown",
                            client.TryGetProperty("version", out var cv) && cv.ValueKind == JsonValueKind.String ? cv.GetString() ?? "" : "");
                    var requested = parameters.TryGetProperty("protocolVersion", out var v) ? v.GetString() : null;
                    result = new { protocolVersion = requested is "2025-03-26" or "2025-06-18" ? requested : "2025-03-26",
                        capabilities = new { tools = new { listChanged = false } }, serverInfo = new { name = server, version = TrexInfo.Version },
                        instructions = server == "trex-memory" ? "Scope is fixed at launch. Memory is advisory; verify against current source." : "Scope is fixed by T-Rex for this invocation." };
                    break;
                case "ping": result = new { }; break;
                case "tools/list": result = new { tools }; break;
                case "tools/call":
                    try
                    {
                        var args = parameters.TryGetProperty("arguments", out var supplied) ? supplied : JsonSerializer.SerializeToElement(new { });
                        var value = await call(parameters.GetProperty("name").GetString() ?? "", args, token).ConfigureAwait(false);
                        // A picture goes as a picture, beside the rest of the answer: a model can't see one written out as text.
                        var picture = value is JsonElement whole ? Spino.SpinoPicture.Of(whole) : null;
                        if (picture is not null) value = Spino.SpinoPicture.Without((JsonElement)value!);
                        var said = new { type = "text", text = JsonSerializer.Serialize(value, Json.Compact) };
                        result = new { content = picture is { } seen ? new object[] { said, new { type = "image", data = seen.Data, mimeType = seen.Mime } } : [said], isError = false };
                    }
                    catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException or IOException or JsonException or KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException)
                    {
                        result = new { content = new[] { new { type = "text", text = Runtime.Redactor.Redact(ex.Message) } }, isError = true };
                    }
                    break;
                default:
                    await output.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Method not found" } }, Wire)).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);
                    return;
            }
            response = new { jsonrpc = "2.0", id, result };
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        { response = new { jsonrpc = "2.0", id, error = new { code = ex is JsonException ? -32700 : -32600, message = "Invalid MCP request" } }; }
        await output.WriteLineAsync(JsonSerializer.Serialize(response, Wire)).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
}
