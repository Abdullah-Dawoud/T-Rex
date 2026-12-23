using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trex.Core.Spino;

/// <summary>
/// One Codex kept running for Spino (its app server, over standard input and output), so a request doesn't pay for Codex starting,
/// reading its settings and connecting to Spino's tools every time. The talk stays in one throwaway thread, so a follow-up knows what
/// was done; its words come back as they are written. It has the same settings a 'codex exec' run gets: Spino's tools only, nothing
/// written, no commands. If the app server can't be used (an older Codex, a protocol change, a crash), Spino goes back to 'codex exec'.
/// </summary>
public sealed class SpinoCodexWarm(string executable, IReadOnlyList<string> overrides, IDictionary<string, string?> environment, string folder,
    Trex.Core.Runtime.ProcessRunner? runner, string? model = null, string? effort = null) : ISpinoSession
{
    /// <summary>A thread this big starts over with the latest of the talk: a long one gets slower and dearer.</summary>
    internal const long MostTokens = 90_000;

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _waiting = [];
    private readonly SpinoKnownTalk _talk = new();
    private SpinoLineProcess? _process;
    private bool _ready;
    private long _nextId, _tokens;
    private string? _thread;
    private string _rules = "";
    private Action<JsonElement>? _notification;

    public bool Unusable { get; private set; }

    /// <summary>True once a thread started with Spino's tools and used or listed them.</summary>
    public bool HasTools { get; private set; }

    public async Task StartAsync(string rules, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ServerAsync(cancellationToken).ConfigureAwait(false);
            if (_thread is null || _rules != rules) await ThreadAsync(rules, cancellationToken).ConfigureAwait(false);
        }
        finally { _turn.Release(); }
    }

    /// <summary>Starts the app server if it isn't running (a few hundred milliseconds, once).</summary>
    private async Task ServerAsync(CancellationToken cancellationToken)
    {
        if (_process is { Running: true } && _ready || Unusable) return;
        Stop();
        try { _process = SpinoLineProcess.Start(executable, ["app-server", .. overrides], environment, folder, runner, Read, Ended); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Unusable = true; throw new InvalidOperationException("Codex didn't start: " + ex.Message, ex); }
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            await RequestAsync("initialize", new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "trex-spino", ["version"] = TrexInfo.Version } }, limit.Token)
                .ConfigureAwait(false);
            _process.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "initialized" });
            _ready = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            Stop();
            if (cancellationToken.IsCancellationRequested) throw;
            Unusable = true;
            throw new InvalidOperationException("Codex's app server didn't answer: " + ex.Message, ex);
        }
    }

    private async Task<string> ThreadAsync(string rules, CancellationToken cancellationToken)
    {
        var start = new JsonObject
        {
            ["cwd"] = folder, ["ephemeral"] = true, ["approvalPolicy"] = "never", ["sandbox"] = "read-only", ["developerInstructions"] = rules,
        };
        if (model is { Length: > 0 }) start["model"] = model;
        JsonElement started;
        try { started = await RequestAsync("thread/start", start, cancellationToken).ConfigureAwait(false); }
        catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested) { Unusable = true; throw; }
        _thread = started.TryGetProperty("thread", out var t) && t.TryGetProperty("id", out var id) ? id.GetString() : null;
        if (_thread is null) { Unusable = true; throw new InvalidOperationException("Codex's app server answered without a thread."); }
        _rules = rules;
        _talk.Forget();
        _tokens = 0;
        return _thread;
    }

    public async Task<string> AskAsync(SpinoAsk ask, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        var release = true;
        try
        {
            await ServerAsync(cancellationToken).ConfigureAwait(false);
            var known = _thread is not null && _rules == ask.Rules && _tokens < MostTokens ? _talk.New(ask.History, ask.Aside) : null;
            // A talk this thread doesn't know: a clean one, so nothing of another chat is in it.
            var threadId = _thread is { } open && _rules == ask.Rules && (known is not null || !_talk.Started) ? open
                : await ThreadAsync(ask.Rules, cancellationToken).ConfigureAwait(false);

            var reply = "";
            string? failure = null;
            var stepped = false;
            string? turnId = null;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _notification = message =>
            {
                var method = Str(message, "method");
                if (method.Length == 0) { done.TrySetException(new IOException("Codex's app server stopped.")); return; }
                var parameters = message.TryGetProperty("params", out var p) ? p : default;
                if (parameters.ValueKind != JsonValueKind.Object || Str(parameters, "threadId") is { Length: > 0 } owner && owner != threadId) return;
                // What is left of an earlier request of the same thread isn't about this one.
                var about = Str(parameters, "turnId") is { Length: > 0 } of ? of : parameters.TryGetProperty("turn", out var its) ? Str(its, "id") : "";
                if (about.Length > 0 && turnId is { Length: > 0 } && about != turnId) return;
                var item = parameters.TryGetProperty("item", out var i) ? i : default;
                switch (method)
                {
                    case "item/started" when Str(item, "type") is "mcpToolCall" or "dynamicToolCall":
                        stepped = HasTools = true;
                        break;
                    case "item/agentMessage/delta" when !stepped && Str(parameters, "delta") is { Length: > 0 } words:
                        ask.Words?.Invoke(words);
                        break;
                    case "item/completed" when Str(item, "type") == "agentMessage" && Str(item, "text") is { Length: > 0 } said:
                        reply = said;
                        break;
                    case "thread/tokenUsage/updated":
                        Count(parameters);
                        break;
                    case "error" when !(parameters.TryGetProperty("willRetry", out var retry) && retry.ValueKind == JsonValueKind.True):
                        failure = parameters.TryGetProperty("error", out var e) && Str(e, "message") is { Length: > 0 } why ? why : "Codex reported an error.";
                        break;
                    case "turn/completed":
                        if (parameters.TryGetProperty("turn", out var turn) && turn.TryGetProperty("error", out var te) && Str(te, "message") is { Length: > 0 } reason)
                            failure ??= reason;
                        done.TrySetResult();
                        break;
                }
            };
            var text = SpinoToolThinker.Message(known ?? ask.History, ask.Said) + ask.Note;
            var turnStart = new JsonObject { ["threadId"] = threadId, ["input"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } } };
            if (model is { Length: > 0 }) turnStart["model"] = model;
            if (effort is { Length: > 0 }) turnStart["effort"] = effort;
            _talk.Begin();
            var begun = BeginAsync();
            async Task BeginAsync()
            {
                // Waited for to its end even when the person stops meanwhile: without its number the request couldn't be stopped.
                var started = await RequestAsync("turn/start", turnStart, CancellationToken.None).ConfigureAwait(false);
                turnId = started.TryGetProperty("turn", out var tt) ? Str(tt, "id") : null;
            }
            try
            {
                try { await begun.WaitAsync(cancellationToken).ConfigureAwait(false); }
                catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested) { Unusable = true; throw; }
                await done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped: Codex stops this request too (and the tool it is running), and the server stays. The next request waits until
                // Codex says this one has ended, so its end isn't taken for the next one's.
                release = false;
                _ = StopTurnAsync(threadId, begun, () => turnId, done.Task, ask);
                throw;
            }
            finally { if (release) _notification = null; }
            if (reply.Length == 0 && failure is not null)
            {
                _thread = null;
                throw new InvalidOperationException("The model failed: Codex: " + failure);
            }
            if (!ask.Aside) _talk.Told(ask.History, ask.Said, SpinoToolThinker.Marked(reply).Reply);
            return reply;
        }
        finally { if (release) _turn.Release(); }
    }

    private async Task StopTurnAsync(string threadId, Task begun, Func<string?> turnId, Task done, SpinoAsk ask)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await begun.WaitAsync(limit.Token).ConfigureAwait(false);
            await RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId() }, limit.Token).ConfigureAwait(false);
            await done.WaitAsync(limit.Token).ConfigureAwait(false);
            _talk.Told(ask.History, ask.Said, "");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException) { Stop(); }
        finally { _notification = null; _turn.Release(); }
    }

    private void Count(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("tokenUsage", out var usage) || !usage.TryGetProperty("last", out var last)) return;
        long Of(string name) => last.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt64() : 0;
        _tokens = Of("inputTokens");
        if (model is { Length: > 0 }) SpinoUsage.Add(model, _tokens, Of("outputTokens"));
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private async Task<JsonElement> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        var process = _process ?? throw new IOException("Codex isn't running.");
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _waiting[id] = answer;
        try
        {
            process.Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            var message = await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (message.TryGetProperty("error", out var error))
                throw new InvalidOperationException(method + ": " + (Str(error, "message") is { Length: > 0 } text ? text : error.GetRawText()));
            return message.TryGetProperty("result", out var result) ? result : default;
        }
        finally { lock (_gate) _waiting.Remove(id); }
    }

    private void Read(SpinoLineProcess from, JsonElement message)
    {
        var hasId = message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number;
        var hasMethod = message.TryGetProperty("method", out _);
        if (hasId && !hasMethod)
        {
            TaskCompletionSource<JsonElement>? waiting;
            lock (_gate) _waiting.TryGetValue(id.GetInt64(), out waiting);
            waiting?.TrySetResult(message);
        }
        // Codex asking for an approval: Spino's runs approve nothing beyond what they were started with.
        else if (hasId) from.Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.GetInt64(), ["result"] = new JsonObject { ["decision"] = "decline" } });
        else if (hasMethod)
        {
            if (Str(message, "method") == "mcpServer/startupStatus/updated" && message.TryGetProperty("params", out var server)
                && Str(server, "name") == SpinoBridge.ServerName) HasTools = Str(server, "status") == "ready";
            _notification?.Invoke(message);
        }
    }

    private void Ended(SpinoLineProcess process)
    {
        if (!ReferenceEquals(process, _process)) return;
        // The server went away: whatever was waiting is told, and the next request starts a new one.
        _ready = false;
        _thread = null;
        List<TaskCompletionSource<JsonElement>> orphans;
        lock (_gate) { orphans = [.. _waiting.Values]; _waiting.Clear(); }
        foreach (var orphan in orphans) orphan.TrySetException(new IOException("Codex's app server stopped."));
        _notification?.Invoke(JsonSerializer.SerializeToElement(new { }));
    }

    private void Stop()
    {
        var process = _process;
        _process = null;
        _ready = false;
        _thread = null;
        _talk.Forget();
        process?.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
