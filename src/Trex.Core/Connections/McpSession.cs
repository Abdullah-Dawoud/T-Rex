using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

/// <summary>The tool answered that it failed. Its server and the connection to it work: calling again would only run it a second time.</summary>
public sealed class McpToolFailedException(string message, string reason) : IOException(message)
{
    /// <summary>The tool's own words about what went wrong.</summary>
    public string Reason { get; } = reason;
}

/// <summary>One MCP session kept alive for every tool call in a T-Rex agent run.</summary>
public sealed class McpSession : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly McpServerSpec _spec;
    private readonly Process? _process;
    private string? _remoteSession;
    private int _nextId = 3;
    private bool _keepPrograms;

    private McpSession(McpServerSpec spec, Process? process) { _spec = spec; _process = process; }

    private Func<CancellationToken, Task<McpSession>>? _open;
    private McpSession? _opened;

    /// <summary>
    /// A server whose tools are known from the last time it answered. It is started by the first call to one of them, so an agent that
    /// needs none of its tools waits for nothing. A tool the server no longer has fails like any other unlisted tool.
    /// </summary>
    internal static McpSession Known(McpServerSpec spec, IReadOnlyList<McpToolDescription> tools, bool offersResources, Func<CancellationToken, Task<McpSession>> open) =>
        new(spec, null) { Tools = tools, _offersResources = offersResources, _open = open };

    private bool _offersResources;

    /// <summary>The server has files to read, now or when it last answered.</summary>
    internal bool OffersResources => _offersResources || Resources.Count > 0 || ResourceTemplates.Count > 0;

    /// <summary>The files as the server lists them itself, never from an earlier time.</summary>
    internal async Task<(IReadOnlyList<McpResourceDescription> Resources, IReadOnlyList<McpResourceTemplateDescription> Templates)> ListResourcesAsync(CancellationToken cancellationToken)
    {
        var session = await OpenedAsync(cancellationToken).ConfigureAwait(false) ?? this;
        return (session.Resources, session.ResourceTemplates);
    }

    private async Task<McpSession?> OpenedAsync(CancellationToken cancellationToken) =>
        _open is null ? null : _opened ??= await _open(cancellationToken).ConfigureAwait(false);

    public IReadOnlyList<McpToolDescription> Tools { get; private set; } = [];
    public IReadOnlyList<McpResourceDescription> Resources { get; private set; } = [];
    public IReadOnlyList<McpResourceTemplateDescription> ResourceTemplates { get; private set; } = [];

    /// <param name="errorLine">Gets each line the server writes to its error stream; without it those lines are dropped.</param>
    /// <param name="keepPrograms">Closing the session ends only the server itself: programs it opened for the person stay open.</param>
    public static async Task<McpSession> OpenAsync(IPlatformService platform, ProcessRunner runner, McpServerSpec spec, CancellationToken cancellationToken,
        Action<string>? errorLine = null, bool keepPrograms = false)
    {
        Process? process = null;
        if (spec.IsRemote)
        {
            // One renewal attempt, on the way into every session: an expired token is replaced before the first call, and a refused
            // refresh is said plainly here rather than turning into a 401 the person cannot explain.
            try { spec = await McpOAuthRenewal.EnsureFreshAsync(platform.SecureStore, spec, new McpOAuthFlow(), cancellationToken).ConfigureAwait(false); }
            catch (McpOAuthException ex) { throw new InvalidOperationException("The sign-in for " + spec.Name + " expired and could not be renewed: " + ex.Message, ex); }
        }
        if (!spec.IsRemote)
        {
            var target = runner.ResolveLaunchTarget(spec.Command, spec.Arguments);
            var info = new ProcessStartInfo(target.FileName)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = platform.Paths.DataRoot,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            };
            if (target.RawArguments is { } raw) info.Arguments = raw;
            else foreach (var argument in target.Arguments) info.ArgumentList.Add(argument);
            // Only the allowlist and the variables this server declares; the user's other secrets stay out.
            info.Environment.Clear();
            foreach (var (name, value) in Platform.ChildEnvironments.ForMcpServer(platform, spec.SecretEnvironment)) info.Environment[name] = value;
            process = Process.Start(info) ?? throw new IOException("The MCP server did not start.");
            process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) errorLine?.Invoke(line); }; // drained, never logged: it may hold secrets
            process.BeginErrorReadLine();
        }
        var session = new McpSession(spec, process) { _keepPrograms = keepPrograms };
        try
        {
            var hello = await session.ExchangeAsync(McpProbe.Initialize, 1, cancellationToken);
            if (hello is null) throw new IOException("The MCP server did not answer initialization.");
            if (hello.Value.TryGetProperty("error", out var error))
                throw new IOException("The MCP server rejected initialization: " + Redactor.Redact(error.ToString()));
            await session.ExchangeAsync(McpProbe.Initialized, 0, cancellationToken);
            var capabilities = hello.Value.GetProperty("result").GetProperty("capabilities");
            var tools = new List<McpToolDescription>();
            if (capabilities.TryGetProperty("tools", out _))
            {
                var listed = await session.ExchangeAsync(McpProbe.ListTools, 2, cancellationToken);
                if (listed is null || listed.Value.TryGetProperty("error", out _))
                {
                    if (!capabilities.TryGetProperty("resources", out _)) throw new IOException("The MCP server did not list tools or resources.");
                }
                else
                {
                    tools.AddRange(McpProbe.Result(hello.Value, listed, Stopwatch.StartNew()).Descriptions);
                    for (var cursor = Cursor(listed.Value); cursor is not null; cursor = Cursor(listed.Value))
                    {
                        listed = await session.RequestAsync("tools/list", new { cursor }, cancellationToken);
                        if (listed is null || listed.Value.TryGetProperty("error", out _)) throw new IOException("The MCP server did not finish listing tools.");
                        tools.AddRange(McpProbe.Result(hello.Value, listed, Stopwatch.StartNew()).Descriptions);
                        if (tools.Count > 1000) throw new IOException("The MCP server listed too many tools.");
                    }
                }
            }
            session.Tools = tools;
            if (capabilities.TryGetProperty("resources", out _))
            {
                var resources = new List<McpResourceDescription>();
                string? cursor = null;
                var resourceListWorked = true;
                do
                {
                    using var optional = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    if (tools.Count > 0) optional.CancelAfter(TimeSpan.FromSeconds(8));
                    JsonElement? page;
                    try { page = await session.RequestAsync("resources/list", cursor is null ? (object)new { } : new { cursor }, optional.Token); }
                    catch (OperationCanceledException) when (tools.Count > 0 && !cancellationToken.IsCancellationRequested) { resourceListWorked = false; break; }
                    if (page is null || page.Value.TryGetProperty("error", out _))
                    {
                        // Some tool servers advertise resources but do not implement listing.
                        // Their working tools must remain usable; a resource-only server still fails.
                        if (tools.Count == 0) throw new IOException("The MCP server did not list resources or tools.");
                        resourceListWorked = false;
                        break;
                    }
                    if (page.Value.TryGetProperty("result", out var result) && result.TryGetProperty("resources", out var array) && array.ValueKind == JsonValueKind.Array)
                        foreach (var item in array.EnumerateArray())
                            if (item.TryGetProperty("uri", out var uri) && uri.ValueKind == JsonValueKind.String && uri.GetString() is { Length: > 0 } address)
                                resources.Add(new McpResourceDescription(address,
                                    item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? address : address,
                                    item.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String ? description.GetString() ?? "" : ""));
                    cursor = Cursor(page.Value);
                    if (resources.Count > 1000) throw new IOException("The MCP server listed too many resources.");
                } while (cursor is not null);
                session.Resources = resources;
                if (!resourceListWorked) return session;
                var templates = new List<McpResourceTemplateDescription>();
                cursor = null;
                do
                {
                    using var optional = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    if (tools.Count > 0) optional.CancelAfter(TimeSpan.FromSeconds(8));
                    JsonElement? page;
                    try { page = await session.RequestAsync("resources/templates/list", cursor is null ? (object)new { } : new { cursor }, optional.Token); }
                    catch (OperationCanceledException) when (tools.Count > 0 && !cancellationToken.IsCancellationRequested) { break; }
                    if (page is null || page.Value.TryGetProperty("error", out _)) break; // templates are optional
                    if (page.Value.TryGetProperty("result", out var result) && result.TryGetProperty("resourceTemplates", out var array) && array.ValueKind == JsonValueKind.Array)
                        foreach (var item in array.EnumerateArray())
                            if (item.TryGetProperty("uriTemplate", out var uri) && uri.ValueKind == JsonValueKind.String && uri.GetString() is { Length: > 0 } address)
                                templates.Add(new McpResourceTemplateDescription(address,
                                    item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? address : address,
                                    item.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String ? description.GetString() ?? "" : ""));
                    cursor = Cursor(page.Value);
                    if (templates.Count > 1000) throw new IOException("The MCP server listed too many resource templates.");
                } while (cursor is not null);
                session.ResourceTemplates = templates;
            }
            return session;
        }
        catch { await session.DisposeAsync(); throw; }
    }

    public async Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Tools.Any(tool => tool.Name == name)) throw new InvalidOperationException("The server does not list this tool.");
        if (await OpenedAsync(cancellationToken).ConfigureAwait(false) is { } opened) return await opened.CallAsync(name, arguments, cancellationToken).ConfigureAwait(false);
        var id = _nextId++;
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name, arguments } });
        var reply = await ExchangeAsync(request, id, cancellationToken);
        if (reply is null) throw new IOException("The tool did not answer.");
        if (reply.Value.TryGetProperty("error", out var error))
            throw new McpToolFailedException("The tool returned an error: " + Redactor.Redact(error.ToString()), Said(error, "message"));
        if (reply.Value.TryGetProperty("result", out var result) && result.TryGetProperty("isError", out var failed) && failed.ValueKind == JsonValueKind.True)
            throw new McpToolFailedException("The tool reported a failed call: " + Redactor.Redact(result.ToString()),
                result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
                    ? string.Join(" ", content.EnumerateArray().Select(block => Said(block, "text")).Where(text => text.Length > 0)) : "");
        return reply.Value.ToString();

        static string Said(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String ? Redactor.Redact(value.GetString() ?? "") : "";
    }

    public async Task<string> ReadResourceAsync(string uri, CancellationToken cancellationToken)
    {
        if (await OpenedAsync(cancellationToken).ConfigureAwait(false) is { } opened) return await opened.ReadResourceAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!Resources.Any(resource => resource.Uri == uri) && !ResourceTemplates.Any(template => TemplateMatches(template.UriTemplate, uri)))
            throw new InvalidOperationException("The server does not list this resource or a matching template.");
        var reply = await RequestAsync("resources/read", new { uri }, cancellationToken);
        if (reply is null) throw new IOException("The resource did not answer.");
        if (reply.Value.TryGetProperty("error", out var error)) throw new IOException("The resource returned an error: " + Redactor.Redact(error.ToString()));
        if (!reply.Value.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Array
            || contents.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("uri", out var address) || address.ValueKind != JsonValueKind.String
                || !(item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                    || item.TryGetProperty("blob", out var blob) && blob.ValueKind == JsonValueKind.String)))
            throw new IOException("The resource returned invalid contents; read verification failed.");
        return result.ToString();
    }

    private async Task<JsonElement?> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        var id = _nextId++;
        return await ExchangeAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }), id, cancellationToken);
    }

    private static string? Cursor(JsonElement reply) => reply.TryGetProperty("result", out var result)
        && result.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
        ? cursor.GetString() : null;

    internal static bool TemplateMatches(string template, string uri)
    {
        if (template.Length > 500 || uri.Length > 2000) return false;
        var pattern = new StringBuilder("^");
        var end = 0;
        foreach (Match variable in Regex.Matches(template, @"\{[^{}]+\}"))
        {
            pattern.Append(Regex.Escape(template[end..variable.Index])).Append(".+");
            end = variable.Index + variable.Length;
        }
        pattern.Append(Regex.Escape(template[end..])).Append('$');
        return Regex.IsMatch(uri, pattern.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>Set after a local server sent an oversized message: the rest of it is still in the pipe, so the session is closed.</summary>
    private volatile bool _broken;

    private async Task<JsonElement?> ExchangeAsync(string request, int id, CancellationToken cancellationToken)
    {
        if (_broken) throw new IOException("The connection to this server was closed after it sent an oversized response. Start a new request to reconnect.");
        if (_process is { } process)
        {
            await process.StandardInput.WriteLineAsync(request.AsMemory(), cancellationToken);
            await process.StandardInput.FlushAsync(cancellationToken);
            if (id == 0) return null;
            try { return await McpProbe.ReadResponseAsync(process.StandardOutput, id, cancellationToken); }
            catch (McpResponseTooLargeException)
            {
                // The rest of the oversized message is still in the pipe; the session cannot be read reliably again.
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                _broken = true;
                throw;
            }
        }
        using var message = new HttpRequestMessage(HttpMethod.Post, _spec.Url) { Content = new StringContent(request, Encoding.UTF8, "application/json") };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Headers.TryAddWithoutValidation("MCP-Protocol-Version", "2025-06-18");
        if (_spec.BearerEnvironmentVariable is { Length: > 0 } bearer && _spec.SecretEnvironment.GetValueOrDefault(bearer) is { Length: > 0 } token)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var (name, value) in _spec.HeaderValues()) message.Headers.TryAddWithoutValidation(name, value);
        if (_remoteSession is not null) message.Headers.TryAddWithoutValidation("Mcp-Session-Id", _remoteSession);
        using var response = await Http.SendAsync(message, cancellationToken);
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var values)) _remoteSession = values.FirstOrDefault() ?? _remoteSession;
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"MCP service returned HTTP {(int)response.StatusCode}.");
        if (id == 0) return null;
        var body = await McpProbe.ReadBoundedBodyAsync(response.Content, McpProbe.MaximumResponseSize, cancellationToken);
        foreach (var line in body.Split('\n'))
        {
            var json = line.StartsWith("data:", StringComparison.Ordinal) ? line[5..].Trim() : line.Trim();
            if (!json.StartsWith('{')) continue;
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.TryGetProperty("id", out var value) && (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number == id
                    || value.ValueKind == JsonValueKind.String && value.GetString() == id.ToString())) return root.Clone();
            }
            catch (JsonException) { }
        }
        return null;
    }

    public ValueTask DisposeAsync()
    {
        if (_opened is { } opened) return opened.DisposeAsync();
        if (_process is { } process)
        {
            if (!_keepPrograms) ProcessRunner.KillTree(process);
            else try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
