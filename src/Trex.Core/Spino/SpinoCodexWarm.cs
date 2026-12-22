using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;

namespace Trex.Core.Spino;

/// <summary>
/// One Codex kept running for Spino (its app server, over standard input and output), so a request doesn't pay for Codex starting,
/// reading its settings and connecting to Spino's tools every time. Each request is a fresh, throwaway thread in it, with the same
/// settings a 'codex exec' run gets: Spino's tools only, nothing written, no commands. If the app server can't be used (an older Codex,
/// a protocol change, a crash), Spino goes back to 'codex exec' for good, so nothing is lost.
/// </summary>
public sealed class SpinoCodexWarm : IAsyncDisposable
{
    private readonly string _executable;
    private readonly IReadOnlyList<string> _overrides;
    private readonly IDictionary<string, string?> _environment;
    private readonly string _folder;
    private readonly Trex.Core.Runtime.ProcessRunner? _runner;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _waiting = [];
    private Process? _process;
    private long _nextId;
    private Action<JsonElement>? _notification;

    /// <summary>True once the app server failed in a way that means this Codex can't be used like this: callers use 'codex exec'.</summary>
    public bool Unusable { get; private set; }

    /// <summary>The settings this server was started with, to tell when Spino's tools or switches changed (a new server is needed).</summary>
    public string Key { get; }

    public SpinoCodexWarm(string executable, IReadOnlyList<string> overrides, IDictionary<string, string?> environment, string folder,
        Trex.Core.Runtime.ProcessRunner? runner)
    {
        _executable = executable;
        _overrides = overrides;
        _environment = environment;
        _folder = folder;
        _runner = runner;
        Key = executable + "\n" + string.Join("\n", overrides);
    }

    /// <summary>Starts the app server if it isn't running (a few hundred milliseconds, once).</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false } || Unusable) return;
        Directory.CreateDirectory(_folder);
        var start = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
        };
        start.Environment.Clear();
        foreach (var (name, value) in _environment) if (value is not null) start.Environment[name] = value;
        SpinoOpenCode.Launch(start, _executable, ["app-server", .. _overrides], _runner);
        try { _process = Process.Start(start) ?? throw new InvalidOperationException("Codex didn't start."); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Unusable = true; throw new InvalidOperationException("Codex didn't start: " + ex.Message, ex); }
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        var reader = _process.StandardOutput;
        _ = Task.Run(() => ReadAsync(reader));
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            await RequestAsync("initialize", new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "trex-spino", ["version"] = TrexInfo.Version } }, limit.Token)
                .ConfigureAwait(false);
            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "initialized" }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            Unusable = true;
            Stop();
            throw new InvalidOperationException("Codex's app server didn't answer: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// One request: a throwaway thread, the prompt, Codex's own loop with Spino's tools, and the last thing it said.
    /// <paramref name="activity"/> gets "tool" when a tool call starts, for timing.
    /// </summary>
    public async Task<string> AskAsync(string prompt, string? model, string? effort, CancellationToken cancellationToken, Action<string>? activity = null)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
            var thread = new JsonObject { ["cwd"] = _folder, ["ephemeral"] = true, ["approvalPolicy"] = "never", ["sandbox"] = "read-only" };
            if (model is { Length: > 0 }) thread["model"] = model;
            JsonElement started;
            try { started = await RequestAsync("thread/start", thread, cancellationToken).ConfigureAwait(false); }
            catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested) { Unusable = true; throw; }
            var threadId = started.TryGetProperty("thread", out var t) && t.TryGetProperty("id", out var id) ? id.GetString() : null;
            if (threadId is null) { Unusable = true; throw new InvalidOperationException("Codex's app server answered without a thread."); }

            var reply = "";
            string? failure = null;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _notification = message =>
            {
                var method = message.TryGetProperty("method", out var m) ? m.GetString() : null;
                var parameters = message.TryGetProperty("params", out var p) ? p : default;
                if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("threadId", out var owner) && owner.GetString() != threadId) return;
                switch (method)
                {
                    case "item/started" when Item(parameters) is { } item && Type(item) is "mcpToolCall" or "dynamicToolCall":
                        activity?.Invoke("tool");
                        break;
                    case "item/completed" when Item(parameters) is { } item && Type(item) == "agentMessage":
                        if (item.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } said) reply = said;
                        break;
                    case "error" when !(parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("willRetry", out var retry) && retry.ValueKind == JsonValueKind.True):
                        failure = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("error", out var e)
                            && e.TryGetProperty("message", out var em) ? em.GetString() : "Codex reported an error.";
                        break;
                    case "turn/completed":
                        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("turn", out var turn)
                            && turn.TryGetProperty("error", out var te) && te.ValueKind == JsonValueKind.Object && te.TryGetProperty("message", out var tm))
                            failure ??= tm.GetString();
                        done.TrySetResult();
                        break;
                }
            };
            var input = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = prompt } };
            var turnStart = new JsonObject { ["threadId"] = threadId, ["input"] = input };
            if (model is { Length: > 0 }) turnStart["model"] = model;
            if (effort is { Length: > 0 }) turnStart["effort"] = effort;
            JsonElement turnStarted;
            try { turnStarted = await RequestAsync("turn/start", turnStart, cancellationToken).ConfigureAwait(false); }
            catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested) { Unusable = true; throw; }
            var turnId = turnStarted.TryGetProperty("turn", out var tt) && tt.TryGetProperty("id", out var tid) ? tid.GetString() : null;
            try { await done.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // Stopped: Codex stops this request too (and the tool it is running), and the server stays for the next one.
                if (turnId is not null)
                    _ = RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId }, CancellationToken.None);
                throw;
            }
            finally { _notification = null; }
            if (reply.Length == 0 && failure is not null) throw new InvalidOperationException("Codex: " + failure);
            return reply;
        }
        finally { _turn.Release(); }
    }

    private static JsonElement? Item(JsonElement parameters) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object ? item : null;

    private static string? Type(JsonElement item) => item.TryGetProperty("type", out var type) ? type.GetString() : null;

    private async Task<JsonElement> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _waiting[id] = answer;
        try
        {
            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }).ConfigureAwait(false);
            var message = await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (message.TryGetProperty("error", out var error))
                throw new InvalidOperationException(method + ": " + (error.TryGetProperty("message", out var text) ? text.GetString() : error.GetRawText()));
            return message.TryGetProperty("result", out var result) ? result : default;
        }
        finally { lock (_gate) _waiting.Remove(id); }
    }

    private async Task SendAsync(JsonObject message)
    {
        var process = _process ?? throw new IOException("Codex isn't running.");
        var line = message.ToJsonString();
        lock (_gate)
        {
            process.StandardInput.Write(line);
            process.StandardInput.Write('\n');
        }
        await process.StandardInput.FlushAsync().ConfigureAwait(false);
    }

    private async Task ReadAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                JsonElement message;
                try { using var document = JsonDocument.Parse(line); message = document.RootElement.Clone(); }
                catch (JsonException) { continue; }
                var hasId = message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number;
                var hasMethod = message.TryGetProperty("method", out _);
                if (hasId && !hasMethod)
                {
                    TaskCompletionSource<JsonElement>? waiting;
                    lock (_gate) _waiting.TryGetValue(id.GetInt64(), out waiting);
                    waiting?.TrySetResult(message);
                }
                else if (hasId && hasMethod)
                {
                    // Codex asking for an approval: Spino's runs approve nothing beyond what they were started with.
                    await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.GetInt64(), ["result"] = new JsonObject { ["decision"] = "decline" } })
                        .ConfigureAwait(false);
                }
                else if (hasMethod) _notification?.Invoke(message);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        // The server went away: whatever was waiting is told, and the next request starts a new one.
        List<TaskCompletionSource<JsonElement>> orphans;
        lock (_gate) { orphans = [.. _waiting.Values]; _waiting.Clear(); }
        foreach (var orphan in orphans) orphan.TrySetException(new IOException("Codex's app server stopped."));
    }

    private void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        try { if (!process.HasExited) Trex.Core.Runtime.ProcessRunner.KillTree(process); } catch (InvalidOperationException) { }
        process.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
