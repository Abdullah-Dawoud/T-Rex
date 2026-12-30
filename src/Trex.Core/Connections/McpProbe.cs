using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

public sealed record McpProbeResult(bool Ok, string ServerName, IReadOnlyList<string> Tools, string Message, TimeSpan Duration)
{
    /// <summary>Text returned by the optional read-only tool call (for example the bridge's list of connected programs).</summary>
    public string ToolOutput { get; init; } = "";
    public IReadOnlyList<McpToolDescription> Descriptions { get; init; } = [];
}

public sealed record McpToolDescription(string Name, string Description, string InputSchema)
{
    /// <summary>
    /// The tool's own declaration that it may delete or overwrite data (MCP's annotations.destructiveHint). A server controls this, so it can
    /// only raise the warning the user sees: it never makes a call look harmless and never skips the question.
    /// </summary>
    public bool DeclaresDestructive { get; init; }

    /// <summary>
    /// The tool's own declaration that it does not change anything (MCP's annotations.readOnlyHint). Recorded for the user's information only:
    /// a server can claim it about a call that deletes, so it never skips the per-call approval.
    /// </summary>
    public bool DeclaresReadOnly { get; init; }
}
public sealed record McpResourceDescription(string Uri, string Name, string Description);
public sealed record McpResourceTemplateDescription(string UriTemplate, string Name, string Description);

/// <summary>
/// Tests an MCP server the way an agent would start it: the MCP handshake
/// (initialize), then tools/list. Nothing else is called, so no tool runs.
/// Local servers are stopped right after the answer.
/// </summary>
public sealed class McpProbe(IPlatformService platform, ProcessRunner runner, TrexLog? log = null)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    internal const string Initialize = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"trex","version":"2.3"}}}""";
    internal const string Initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";
    internal const string ListTools = """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""";

    /// <param name="readOnlyTool">A read-only tool to call after the handshake (for example "autodesk_list_instances"); it is called
    /// every two seconds for up to <paramref name="toolWait"/> until it returns something, so programs that connect late are seen.</param>
    public Task<McpProbeResult> TestAsync(McpServerSpec spec, CancellationToken cancellationToken, TimeSpan? timeout = null, string? readOnlyTool = null, TimeSpan? toolWait = null) =>
        spec.IsRemote ? TestRemoteAsync(spec, cancellationToken) : TestLocalAsync(spec, timeout ?? TimeSpan.FromSeconds(120), cancellationToken, readOnlyTool, toolWait ?? TimeSpan.Zero);

    public Task<McpSession> OpenSessionAsync(McpServerSpec spec, CancellationToken cancellationToken) =>
        McpSession.OpenAsync(platform, runner, spec, cancellationToken);

    private static readonly TimeSpan KnownFor = TimeSpan.FromDays(3);
    private static readonly object KnownGate = new();
    private string KnownFolder => Path.Combine(platform.Paths.DataRoot, "cache", "mcp-tools");
    private string KnownFile(McpServerSpec spec) => Path.Combine(KnownFolder, McpCallPolicy.Fingerprint(spec)[..32] + ".json");

    /// <summary>
    /// A session for an agent that may or may not use the server. When the same server (same command, address and sign-in) answered within
    /// the last days, its tool list is taken from then and the server starts on the first call; otherwise it is opened now and remembered.
    /// Starting every server before every question took up to twelve seconds, mostly for tools nobody called.
    /// </summary>
    public async Task<McpSession> OpenWhenUsedAsync(McpServerSpec spec, CancellationToken cancellationToken)
    {
        if (Known(spec) is { Tools.Count: > 0 } known)
            return McpSession.Known(spec, known.Tools, known.Resources, async token =>
            {
                try { return await OpenSessionAsync(spec, token).ConfigureAwait(false); }
                catch { Forget(spec); throw; }
            });
        var session = await OpenSessionAsync(spec, cancellationToken).ConfigureAwait(false);
        // Of the files a server offers only that there are some is remembered: which ones changes all the time.
        if (session.Tools.Count > 0) Remember(spec, new(session.Tools, session.OffersResources));
        return session;
    }

    private sealed record KnownServer(IReadOnlyList<McpToolDescription> Tools, bool Resources);

    private KnownServer? Known(McpServerSpec spec)
    {
        try
        {
            var file = new FileInfo(KnownFile(spec));
            if (!file.Exists || file.Length > 2_000_000 || DateTime.UtcNow - file.LastWriteTimeUtc > KnownFor) return null;
            lock (KnownGate) return JsonSerializer.Deserialize<KnownServer>(File.ReadAllText(file.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Remember(McpServerSpec spec, KnownServer known)
    {
        try
        {
            lock (KnownGate) { Directory.CreateDirectory(KnownFolder); File.WriteAllText(KnownFile(spec), JsonSerializer.Serialize(known)); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Forget(McpServerSpec spec)
    {
        try { lock (KnownGate) File.Delete(KnownFile(spec)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Calls one listed tool through T-Rex. The caller enforces user permissions before invoking this method.</summary>
    public async Task<string> CallAsync(McpServerSpec spec, string tool, JsonElement arguments, CancellationToken cancellationToken)
    {
        var result = spec.IsRemote
            ? await TestRemoteAsync(spec, cancellationToken, tool, arguments).ConfigureAwait(false)
            : await TestLocalAsync(spec, TimeSpan.FromSeconds(90), cancellationToken, tool, TimeSpan.Zero, arguments).ConfigureAwait(false);
        if (!result.Ok) throw new IOException(result.Message);
        if (!result.Tools.Contains(tool, StringComparer.Ordinal)) throw new InvalidOperationException("The server does not list this tool.");
        if (string.IsNullOrWhiteSpace(result.ToolOutput)) throw new IOException("The tool did not answer.");
        using (var reply = JsonDocument.Parse(result.ToolOutput))
        {
            if (reply.RootElement.TryGetProperty("error", out var error)) throw new IOException("The tool returned an error: " + Redactor.Redact(error.ToString()));
            if (reply.RootElement.TryGetProperty("result", out var body) && body.TryGetProperty("isError", out var failed) && failed.ValueKind == JsonValueKind.True)
                throw new IOException("The tool reported a failed call: " + Redactor.Redact(body.ToString()));
        }
        return result.ToolOutput;
    }

    private async Task<McpProbeResult> TestLocalAsync(McpServerSpec spec, TimeSpan timeout, CancellationToken cancellationToken, string? readOnlyTool, TimeSpan toolWait, JsonElement? arguments = null)
    {
        var watch = Stopwatch.StartNew();
        ProcessRunner.LaunchTarget target;
        try { target = runner.ResolveLaunchTarget(spec.Command, spec.Arguments); }
        catch (InvalidOperationException ex) { return new(false, "", [], ex.Message, watch.Elapsed); }
        var info = new ProcessStartInfo(target.FileName)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = platform.Paths.DataRoot,
        };
        if (target.RawArguments is { } raw) info.Arguments = raw;
        else foreach (var argument in target.Arguments) info.ArgumentList.Add(argument);
        // Only the allowlist and the variables this server declares; the user's other secrets stay out.
        info.Environment.Clear();
        foreach (var (name, value) in Platform.ChildEnvironments.ForMcpServer(platform, spec.SecretEnvironment)) info.Environment[name] = value;
        Process process;
        try { process = Process.Start(info) ?? throw new InvalidOperationException("The server did not start."); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(false, "", [], $"Could not start {Path.GetFileName(spec.Command)}: {ex.Message}", watch.Elapsed);
        }
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line && errors.Length < 4000) errors.AppendLine(line); };
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.StandardInput.WriteLineAsync(Initialize.AsMemory(), limit.Token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(limit.Token).ConfigureAwait(false);
            var hello = await ReadResponseAsync(process.StandardOutput, 1, limit.Token).ConfigureAwait(false);
            if (hello is null) return Failed("The server stopped before answering.", errors, watch);
            if (Error(hello.Value) is { } helloError) return Failed("The server refused the connection: " + helloError, errors, watch);
            await process.StandardInput.WriteLineAsync(Initialized.AsMemory(), limit.Token).ConfigureAwait(false);
            await process.StandardInput.WriteLineAsync(ListTools.AsMemory(), limit.Token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(limit.Token).ConfigureAwait(false);
            var tools = await ReadResponseAsync(process.StandardOutput, 2, limit.Token).ConfigureAwait(false);
            var result = Result(hello.Value, tools, watch);
            if (readOnlyTool is null || !result.Ok) return result;
            if (!result.Tools.Contains(readOnlyTool)) return result with { Ok = false, Message = $"The server does not list the expected tool {readOnlyTool}." };
            var output = "";
            var until = DateTimeOffset.UtcNow + toolWait;
            for (var id = 3; ; id++)
            {
                var call = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name = readOnlyTool, arguments = arguments ?? JsonSerializer.SerializeToElement(new { }) } });
                await process.StandardInput.WriteLineAsync(call.AsMemory(), limit.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(limit.Token).ConfigureAwait(false);
                output = (await ReadResponseAsync(process.StandardOutput, id, limit.Token).ConfigureAwait(false))?.ToString() ?? "";
                if (output.Contains("product", StringComparison.OrdinalIgnoreCase) || DateTimeOffset.UtcNow >= until) break;
                await Task.Delay(TimeSpan.FromSeconds(2), limit.Token).ConfigureAwait(false);
            }
            return ToolFailure(output) is { } failure
                ? result with { Ok = false, Message = failure, ToolOutput = output }
                : result with { ToolOutput = output };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"The server did not answer within {timeout.TotalSeconds:0} seconds.", errors, watch);
        }
        catch (IOException ex) { return Failed("The server closed the connection: " + ex.Message, errors, watch); }
        finally
        {
            ProcessRunner.KillTree(process);
            process.Dispose();
        }
    }

    private async Task<McpProbeResult> TestRemoteAsync(McpServerSpec spec, CancellationToken cancellationToken, string? tool = null, JsonElement? arguments = null)
    {
        var watch = Stopwatch.StartNew();
        // A token that expired since the person signed in is renewed here, so the call goes out with a working one.
        try { spec = await McpOAuthRenewal.EnsureFreshAsync(platform.SecureStore, spec, new McpOAuthFlow(log), cancellationToken).ConfigureAwait(false); }
        catch (McpOAuthException ex) { return new(false, "", [], "The sign-in for this server expired and could not be renewed: " + ex.Message + " Sign in again to connect it.", watch.Elapsed); }
        var token = spec.BearerEnvironmentVariable is { Length: > 0 } variable ? spec.SecretEnvironment.GetValueOrDefault(variable) : null;
        string? session = null;
        async Task<JsonElement?> PostAsync(string body, int id)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-06-18");
            if (token is { Length: > 0 }) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            foreach (var (name, value) in spec.HeaderValues()) request.Headers.TryAddWithoutValidation(name, value);
            if (session is not null) request.Headers.Add("Mcp-Session-Id", session);
            using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var values)) session = values.FirstOrDefault() ?? session;
            if (id == 0) return null;
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException((int)response.StatusCode is 401 or 403 ? "The service did not accept the key or token (HTTP " + (int)response.StatusCode + ")." : "HTTP " + (int)response.StatusCode);
            var text = await ReadBoundedBodyAsync(response.Content, MaximumResponseSize, cancellationToken).ConfigureAwait(false);
            foreach (var line in text.Split('\n'))
            {
                var json = line.StartsWith("data:", StringComparison.Ordinal) ? line[5..].Trim() : line.Trim();
                if (Parse(json) is { } message && IdOf(message) == id) return message;
            }
            return null;
        }
        try
        {
            var hello = await PostAsync(Initialize, 1).ConfigureAwait(false);
            if (hello is null) return new(false, "", [], "The service answered, but not with an MCP handshake.", watch.Elapsed);
            if (Error(hello.Value) is { } error) return new(false, "", [], "The service refused the connection: " + error, watch.Elapsed);
            await PostAsync(Initialized, 0).ConfigureAwait(false);
            var result = Result(hello.Value, await PostAsync(ListTools, 2).ConfigureAwait(false), watch);
            if (tool is null || !result.Ok) return result;
            if (!result.Tools.Contains(tool, StringComparer.Ordinal)) return result with { Ok = false, Message = $"The service does not list the expected tool {tool}." };
            var call = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name = tool, arguments = arguments ?? JsonSerializer.SerializeToElement(new { }) } });
            var reply = await PostAsync(call, 3).ConfigureAwait(false);
            var output = reply?.ToString() ?? "";
            return ToolFailure(output) is { } failure
                ? result with { Ok = false, Message = failure, ToolOutput = output }
                : result with { ToolOutput = output };
        }
        catch (HttpRequestException ex) { return new(false, "", [], "Could not reach the service: " + Redactor.Redact(ex.Message), watch.Elapsed); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(false, "", [], "The service did not answer in time.", watch.Elapsed); }
    }

    /// <summary>The most characters (local) or bytes (remote) T-Rex reads for one message from a connected server.</summary>
    internal static int MaximumResponseSize { get; set; } = 8 * 1024 * 1024;

    /// <summary>Reads newline-delimited JSON-RPC until the response with the given id (notifications and logs are skipped).</summary>
    internal static async Task<JsonElement?> ReadResponseAsync(TextReader reader, int id, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await ReadBoundedLineAsync(reader, MaximumResponseSize, cancellationToken).ConfigureAwait(false);
            if (line is null) return null;
            if (Parse(line.Trim()) is { } message && IdOf(message) == id) return message;
        }
    }

    /// <summary>
    /// One line, or null at the end of the stream. A line longer than the limit is not buffered: reading stops with
    /// <see cref="McpResponseTooLargeException"/>, so one oversized message cannot exhaust memory.
    /// </summary>
    internal static async Task<string?> ReadBoundedLineAsync(TextReader reader, int limit, CancellationToken cancellationToken)
    {
        var line = new System.Text.StringBuilder();
        var next = new char[1];
        while (true)
        {
            if (await reader.ReadAsync(next.AsMemory(), cancellationToken).ConfigureAwait(false) == 0)
                return line.Length == 0 ? null : line.ToString();
            if (next[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length >= limit) throw new McpResponseTooLargeException(limit);
            line.Append(next[0]);
        }
    }

    /// <summary>The body of an HTTP response, read up to the limit; a larger body ends with <see cref="McpResponseTooLargeException"/>.</summary>
    internal static async Task<string> ReadBoundedBodyAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long declared && declared > limit) throw new McpResponseTooLargeException(limit);
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit) throw new McpResponseTooLargeException(limit);
            buffer.Write(chunk, 0, read);
        }
        var charset = content.Headers.ContentType?.CharSet;
        var encoding = System.Text.Encoding.UTF8;
        if (charset is { Length: > 0 }) try { encoding = System.Text.Encoding.GetEncoding(charset.Trim('"')); } catch (ArgumentException) { }
        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    internal static McpProbeResult Result(JsonElement hello, JsonElement? tools, Stopwatch watch)
    {
        var name = hello.TryGetProperty("result", out var result) && result.TryGetProperty("serverInfo", out var info) && info.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        var capabilities = result.TryGetProperty("capabilities", out var caps) ? caps : default;
        var offersResources = capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("resources", out _);
        if (tools is null || tools.Value.TryGetProperty("error", out _))
            return offersResources
                ? new(true, name, [], "Tool list unavailable; checking listed resources.", watch.Elapsed)
                : new(false, name, [], "The server did not list tools or resources.", watch.Elapsed);
        var names = new List<string>();
        var descriptions = new List<McpToolDescription>();
        if (tools is { } list && list.TryGetProperty("result", out var toolResult) && toolResult.TryGetProperty("tools", out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var tool in array.EnumerateArray())
                if (tool.TryGetProperty("name", out var toolName) && toolName.ValueKind == JsonValueKind.String)
                {
                    var toolNameText = toolName.GetString()!;
                    names.Add(toolNameText);
                    descriptions.Add(new McpToolDescription(toolNameText,
                        tool.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String ? description.GetString() ?? "" : "",
                        tool.TryGetProperty("inputSchema", out var schema) ? schema.GetRawText() : "{}")
                    {
                        DeclaresDestructive = Declares(tool, "destructiveHint"),
                        DeclaresReadOnly = Declares(tool, "readOnlyHint"),
                    });
                }
        var message = names.Count > 0 ? $"Connected{(name.Length > 0 ? " to " + name : "")}: {names.Count} tool{(names.Count == 1 ? "" : "s")} available." : $"Connected{(name.Length > 0 ? " to " + name : "")}, but it listed no tools.";
        return new McpProbeResult(true, name, names, message, watch.Elapsed) { Descriptions = descriptions };
    }

    /// <summary>
    /// True when a tool entry declares a hint, as MCP defines it: annotations.{name} set to exactly true. A string, a number or a missing
    /// annotations object is not a declaration.
    /// </summary>
    internal static bool Declares(JsonElement tool, string name) =>
        tool.TryGetProperty("annotations", out var annotations) && annotations.ValueKind == JsonValueKind.Object
        && annotations.TryGetProperty(name, out var hint) && hint.ValueKind is JsonValueKind.True;

    private static string? ToolFailure(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return "The read-only tool did not answer.";
        try
        {
            using var document = JsonDocument.Parse(output);
            var reply = document.RootElement;
            if (reply.TryGetProperty("error", out var error)) return "The read-only tool failed: " + Redactor.Redact(error.ToString());
            if (reply.TryGetProperty("result", out var result) && result.TryGetProperty("isError", out var failed) && failed.ValueKind == JsonValueKind.True)
                return "The read-only tool reported a failed call: " + Redactor.Redact(result.ToString());
        }
        catch (JsonException) { return "The read-only tool returned invalid JSON."; }
        return null;
    }

    private McpProbeResult Failed(string message, StringBuilder errors, Stopwatch watch)
    {
        var detail = errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("not found", StringComparison.OrdinalIgnoreCase));
        log?.Write("mcp_probe_failed", new { message });
        return new(false, "", [], message + (detail is { Length: > 0 } ? " " + Redactor.Redact(detail.Length > 300 ? detail[..300] : detail) : ""), watch.Elapsed);
    }

    private static JsonElement? Parse(string line)
    {
        if (line.Length == 0 || line[0] != '{') return null;
        try { using var document = JsonDocument.Parse(line); return document.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    /// <summary>The response id; servers that answer a numeric id with a string ("1") are accepted too.</summary>
    private static int? IdOf(JsonElement message) =>
        !message.TryGetProperty("id", out var id) ? null
        : id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) ? value
        : id.ValueKind == JsonValueKind.String && int.TryParse(id.GetString(), out var text) ? text : null;

    private static string? Error(JsonElement message) =>
        message.TryGetProperty("error", out var error) ? error.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : error.ToString() : null;
}

/// <summary>A connected server sent one message larger than T-Rex reads. The call fails; nothing more of the message is kept.</summary>
public sealed class McpResponseTooLargeException(int limit)
    : IOException($"The connected server sent a response larger than {limit / (1024 * 1024)} MiB. T-Rex stopped reading it and the call failed.");
