using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>
/// OpenCode 2 kept running for Spino: a private server with Spino's own agent (Spino's instructions, Spino's tools and nothing else), on
/// this computer only and behind a password made at start. The talk stays in one session, a request is one message to it, and the words
/// come back as they are written. OpenCode's own short retries of a busy model are left to it, as in T-Rex; a refusal is told as it is.
/// </summary>
public sealed class SpinoOpenCodeWarm(string executable, string folder, string model, McpServerSpec? tools, TrexLog? log = null,
    Trex.Core.Runtime.ProcessRunner? runner = null, string? variant = null) : ISpinoSession
{
    internal const long MostTokens = 60_000;

    /// <summary>How long OpenCode may go on retrying a model that answers nothing before the person is told why.</summary>
    internal static readonly TimeSpan RetryPatience = TimeSpan.FromSeconds(12);

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly SpinoKnownTalk _talk = new();
    private Process? _process;
    private IDisposable? _contained;
    private Uri? _base;
    private CancellationTokenSource? _listening;
    private string _password = "", _rules = "";
    /// <summary>The last lines the server wrote, so a server that ends says why.</summary>
    private readonly Queue<string> _lastLines = new();
    private string? _session;
    private long _tokens;
    private volatile Turn? _current;

    public bool Unusable { get; private set; }
    public bool HasTools { get; private set; }

    private sealed class Turn(string session, Action<string>? words)
    {
        public string Session { get; } = session;
        public Action<string>? Words { get; } = words;
        public bool Stepped { get; set; }
        public string Last { get; set; } = "";
        public long RetryingSince { get; set; }
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task StartAsync(string rules, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ServerAsync(rules, cancellationToken).ConfigureAwait(false);
            _session ??= await OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _turn.Release(); }
    }

    private bool Running { get { try { return _process is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }

    private async Task ServerAsync(string rules, CancellationToken cancellationToken)
    {
        if (Running && _rules == rules) return;
        Stop();
        Directory.CreateDirectory(folder);
        _password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var start = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        var port = FreePort();
        SpinoOpenCode.Launch(start, executable, ["serve", "--hostname", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)], runner);
        start.Environment["OPENCODE_SERVER_PASSWORD"] = _password;
        start.Environment["OPENCODE_CONFIG_CONTENT"] = SpinoOpenCode.Config(tools, rules);
        start.Environment["OPENCODE_PERMISSION"] = SpinoOpenCode.NothingOfItsOwn;
        var said = new StringBuilder();
        lock (_lastLines) _lastLines.Clear();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { _process = Process.Start(start) ?? throw new InvalidOperationException("no process"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Unusable = true; throw new InvalidOperationException("OpenCode didn't start: " + ex.Message, ex); }
        _contained = SpinoLineProcess.Contain(_process);
        void Keep(string? line)
        {
            if (line is null) { ready.TrySetException(new InvalidOperationException("it stopped")); return; }
            lock (said) if (said.Length < 2000) said.AppendLine(line);
            lock (_lastLines) { if (line.Trim().Length > 0) _lastLines.Enqueue(line.Trim()); while (_lastLines.Count > 3) _lastLines.Dequeue(); }
            if (line.Contains("listening on", StringComparison.OrdinalIgnoreCase)) ready.TrySetResult();
        }
        _process.OutputDataReceived += (_, e) => Keep(e.Data);
        _process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Keep(line); };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _base = new Uri($"http://127.0.0.1:{port}/");
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            var listening = _listening = new CancellationTokenSource();
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = ListenAsync(open, listening.Token);
            await open.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            _rules = rules;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or HttpRequestException or IOException)
        {
            Unusable = true;
            Stop();
            string output;
            lock (said) output = said.ToString().Trim();
            throw new InvalidOperationException("OpenCode's server didn't get ready: " + (output.Length > 0 ? Shorten(output) : ex.Message), ex);
        }
        catch (OperationCanceledException) { Stop(); throw; }
    }

    private async Task<string> OpenAsync(CancellationToken cancellationToken)
    {
        var (provider, id) = SpinoOpenCode.SplitModel(model);
        var chosen = new JsonObject { ["providerID"] = provider, ["id"] = id };
        if (variant is { Length: > 0 }) chosen["variant"] = variant;
        using var document = await SendAsync(HttpMethod.Post, "api/session", new JsonObject
        {
            ["agent"] = SpinoOpenCode.AgentName, ["title"] = "Spino", ["model"] = chosen,
        }, cancellationToken).ConfigureAwait(false);
        var session = document!.RootElement.GetProperty("data").GetProperty("id").GetString() ?? throw new InvalidOperationException("OpenCode gave no session.");
        _talk.Forget();
        _tokens = 0;
        if (tools is not null) HasTools = await ToolsAsync(cancellationToken).ConfigureAwait(false);
        return session;
    }

    /// <summary>Whether the server has Spino's tools connected: it connects to them just after it starts, so it is asked a few times.</summary>
    private async Task<bool> ToolsAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 40; i++)
        {
            using var document = await SendAsync(HttpMethod.Get, "api/mcp", null, cancellationToken).ConfigureAwait(false);
            if (document!.RootElement.TryGetProperty("data", out var servers) && servers.ValueKind == JsonValueKind.Array)
                foreach (var server in servers.EnumerateArray())
                    if (Str(server, "name") == tools!.Name && server.TryGetProperty("status", out var status))
                    {
                        if (Str(status, "status") == "connected") return true;
                        if (Str(status, "status") == "failed") { log?.Write("spino_opencode_tools_failed", new { why = Shorten(Str(status, "error")) }); return false; }
                    }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    public async Task<string> AskAsync(SpinoAsk ask, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        var release = true;
        try
        {
            await ServerAsync(ask.Rules, cancellationToken).ConfigureAwait(false);
            var known = _session is not null && _tokens < MostTokens ? _talk.New(ask.History, ask.Aside) : null;
            // A talk this session doesn't know: a clean one, so nothing of another chat is in it.
            if (_session is not null && known is null && (_talk.Started || _tokens >= MostTokens)) Drop();
            var session = _session ??= await OpenAsync(cancellationToken).ConfigureAwait(false);
            var turn = _current = new Turn(session, ask.Words);
            _talk.Begin();
            try
            {
                using (await SendAsync(HttpMethod.Post, "api/session/" + session + "/prompt",
                    new JsonObject { ["text"] = SpinoToolThinker.Message(known ?? ask.History, ask.Said) + ask.Note }, cancellationToken).ConfigureAwait(false)) { }
                await turn.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped: the next request waits until OpenCode says this one has ended, so its end isn't taken for the next one's.
                release = false;
                _ = InterruptAsync(turn, ask);
                throw;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException) { _current = null; Drop(); throw; }
            _current = null;
            if (!ask.Aside) _talk.Told(ask.History, ask.Said, SpinoToolThinker.Marked(turn.Last).Reply);
            return turn.Last;
        }
        finally { if (release) _turn.Release(); }
    }

    /// <summary>The server's events: every step, word and end of the running request.</summary>
    private async Task ListenAsync(TaskCompletionSource open, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(HttpMethod.Get, "api/event");
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), Encoding.UTF8);
            open.TrySetResult();
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                try { using var document = JsonDocument.Parse(line[5..]); Read(document.RootElement); }
                // An event of another shape than known: the ones after it still count.
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException) { }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            open.TrySetException(new IOException("OpenCode's server gave no events: " + ex.Message));
        }
        finally
        {
            // Nobody hears this server any more: the next request starts it again.
            if (_listening is { } mine && mine.Token == cancellationToken) _rules = "\0";
            _current?.Done.TrySetException(new IOException("OpenCode's server stopped" + Why()));
        }
    }

    private string Why()
    {
        lock (_lastLines) return _lastLines.LastOrDefault(line => !line.Contains("listening on", StringComparison.OrdinalIgnoreCase)) is { } line
            ? ": " + Shorten(Redactor.Redact(line)) : ".";
    }

    private void Read(JsonElement message)
    {
        if (_current is not { } turn || !message.TryGetProperty("data", out var data) || Str(data, "sessionID") != turn.Session) return;
        switch (Str(message, "type"))
        {
            case "session.text.delta" when Str(data, "delta") is { Length: > 0 } words:
                turn.RetryingSince = 0;
                if (!turn.Stepped) turn.Words?.Invoke(words);
                break;
            case "session.text.ended" when Str(data, "text") is { Length: > 0 } text:
                turn.Last = text;
                break;
            case "session.tool.input.started" or "session.tool.called":
                turn.Stepped = true;
                turn.RetryingSince = 0;
                break;
            case "session.step.ended" when data.TryGetProperty("tokens", out var tokens):
                long Of(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt64() : 0;
                _tokens = Of(tokens, "input") + (tokens.TryGetProperty("cache", out var cache) ? Of(cache, "read") + Of(cache, "write") : 0);
                SpinoUsage.Add(model, _tokens, Of(tokens, "output"));
                break;
            // A busy model: OpenCode tries again by itself, as it does for T-Rex. Only one that keeps failing is given up on.
            case "session.retry.scheduled":
                if (turn.RetryingSince == 0) turn.RetryingSince = Environment.TickCount64;
                else if (Environment.TickCount64 - turn.RetryingSince > RetryPatience.TotalMilliseconds) Fail(turn, data);
                break;
            case "session.execution.failed":
                Fail(turn, data);
                break;
            case "session.execution.succeeded" or "session.execution.interrupted":
                turn.Done.TrySetResult();
                break;
        }
    }

    private static void Fail(Turn turn, JsonElement data)
    {
        var why = data.TryGetProperty("error", out var error) ? error.ValueKind == JsonValueKind.String ? error.GetString() ?? "" : Str(error, "message") : Str(data, "message");
        turn.Done.TrySetException(new InvalidOperationException("The model failed: OpenCode: " + (why.Length > 0 ? Shorten(why) : "the model's service keeps failing.")));
    }

    private async Task InterruptAsync(Turn turn, SpinoAsk ask)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using (await SendAsync(HttpMethod.Post, "api/session/" + turn.Session + "/interrupt", new JsonObject(), limit.Token).ConfigureAwait(false)) { }
            await turn.Done.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            _talk.Told(ask.History, ask.Said, "");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { Drop(); }
        finally { _current = null; _turn.Release(); }
    }

    /// <summary>Leaves the session and deletes it: Spino's talks don't stay in the person's OpenCode history.</summary>
    private void Drop()
    {
        var session = _session;
        _session = null;
        _talk.Forget();
        if (session is not null && Running) _ = DeleteAsync(session);
    }

    private async Task DeleteAsync(string session)
    {
        try { using var _ = await SendAsync(HttpMethod.Delete, "api/session/" + session, null, new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException) { }
    }

    private async Task<JsonDocument?> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = Request(method, path);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("OpenCode answered " + (int)response.StatusCode + ": " + Shorten(text));
            return text.Length == 0 ? null : JsonDocument.Parse(text);
        }
        catch (HttpRequestException ex) { throw new IOException("OpenCode's server didn't answer: " + ex.Message, ex); }
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(_base ?? throw new IOException("OpenCode's server isn't running."), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + _password)));
        return request;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    private void Stop()
    {
        var process = _process;
        _process = null;
        _session = null;
        HasTools = false;
        _talk.Forget();
        _listening?.Cancel();
        _listening = null;
        if (process is null) return;
        try { if (!process.HasExited) Trex.Core.Runtime.ProcessRunner.KillTree(process); } catch (InvalidOperationException) { }
        _contained?.Dispose();
        _contained = null;
        process.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is { } session && Running) await DeleteAsync(session).ConfigureAwait(false);
        Stop();
    }
}
