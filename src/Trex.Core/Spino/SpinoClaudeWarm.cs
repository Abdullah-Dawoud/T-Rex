using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trex.Core.Spino;

/// <summary>
/// One Claude Code kept running for Spino, with Spino's instructions and Spino's tools only. A request is one line on its input: no
/// start-up, no settings to read, no tools to connect, and it remembers the talk and what it did, so a follow-up starts at once. Its
/// words come back as it writes them. If it can't be used like this (an older Claude Code), Spino runs Claude Code once per request.
/// </summary>
public sealed class SpinoClaudeWarm : ISpinoSession
{
    /// <summary>A session that has read this many tokens starts over with the latest of the talk: a long one gets slower and dearer.</summary>
    internal const long MostTokens = 90_000;

    private readonly string _executable;
    private readonly Func<string, IReadOnlyList<string>> _arguments;
    private readonly IDictionary<string, string?> _environment;
    private readonly string _folder;
    private readonly Trex.Core.Runtime.ProcessRunner? _runner;
    private readonly string _model;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly SpinoKnownTalk _talk = new();
    private SpinoLineProcess? _process;
    private string _rules = "";
    private Turn? _current;
    private long _tokens;
    private int _failedStarts;

    /// <param name="arguments">Claude Code's arguments, given the file that holds Spino's instructions.</param>
    public SpinoClaudeWarm(string executable, Func<string, IReadOnlyList<string>> arguments, IDictionary<string, string?> environment, string folder,
        Trex.Core.Runtime.ProcessRunner? runner, string model = "")
    {
        _executable = executable;
        _arguments = arguments;
        _environment = environment;
        _folder = folder;
        _runner = runner;
        _model = model;
    }

    public bool Unusable { get; private set; }
    public bool HasTools { get; private set; }

    private sealed class Turn(Action<string>? words)
    {
        public Action<string>? Words { get; } = words;
        public bool Stepped { get; set; }
        public TaskCompletionSource<JsonElement> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task StartAsync(string rules, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { Ensure(rules); }
        finally { _turn.Release(); }
    }

    private SpinoLineProcess Ensure(string rules)
    {
        if (_process is { Running: true } running && _rules == rules) return running;
        Stop();
        Directory.CreateDirectory(_folder);
        // The instructions go in a file: they are longer than a command line safely takes.
        var file = Path.Combine(_folder, "spino-rules.txt");
        File.WriteAllText(file, rules);
        try { _process = SpinoLineProcess.Start(_executable, _arguments(file), _environment, _folder, _runner, Read, Ended); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Unusable = true; throw new InvalidOperationException("Claude Code didn't start: " + ex.Message, ex); }
        _rules = rules;
        return _process;
    }

    public async Task<string> AskAsync(SpinoAsk ask, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        var release = true;
        try
        {
            if (_tokens > MostTokens) Stop();
            var known = _process is { Running: true } && _rules == ask.Rules ? _talk.New(ask.History, ask.Aside) : null;
            // A talk this session doesn't know: a clean one, so nothing of another chat is in it.
            if (known is null && _talk.Started) Stop();
            var process = Ensure(ask.Rules);
            var turn = _current = new Turn(ask.Words);
            process.Send(new JsonObject
            {
                ["type"] = "user",
                ["message"] = new JsonObject { ["role"] = "user", ["content"] = SpinoToolThinker.Message(known ?? ask.History, ask.Said) + ask.Note },
            });
            _talk.Begin();
            JsonElement result;
            try { result = await turn.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                // Stopped: Claude Code drops what it is doing and stays ready, still knowing what it did so far.
                release = false;
                _ = InterruptAsync(process, turn, ask);
                throw;
            }
            _current = null;
            _failedStarts = 0;
            var text = result.TryGetProperty("result", out var said) && said.ValueKind == JsonValueKind.String ? said.GetString() ?? "" : "";
            Count(result);
            if (result.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True)
            {
                Stop();
                throw new InvalidOperationException("The model failed: Claude Code: " + (text.Length > 0 ? Shorten(text) : "it stopped without an answer."));
            }
            if (!ask.Aside) _talk.Told(ask.History, ask.Said, SpinoToolThinker.Marked(text).Reply);
            return text;
        }
        finally { if (release) _turn.Release(); }
    }

    private async Task InterruptAsync(SpinoLineProcess process, Turn turn, SpinoAsk ask)
    {
        try
        {
            process.Send(new JsonObject
            {
                ["type"] = "control_request", ["request_id"] = Guid.NewGuid().ToString("N"), ["request"] = new JsonObject { ["subtype"] = "interrupt" },
            });
            await turn.Done.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            _talk.Told(ask.History, ask.Said, "");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { Stop(); }
        finally { _current = null; _turn.Release(); }
    }

    private void Read(SpinoLineProcess from, JsonElement message)
    {
        if (!ReferenceEquals(from, _process)) return;
        switch (Str(message, "type"))
        {
            case "system" when Str(message, "subtype") == "init":
                HasTools = message.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Array
                    && servers.EnumerateArray().Any(server => Str(server, "name") == SpinoBridge.ServerName && Str(server, "status") == "connected");
                break;
            case "stream_event" when message.TryGetProperty("event", out var e) && _current is { } turn:
                if (Str(e, "type") == "content_block_start" && e.TryGetProperty("content_block", out var block) && Str(block, "type").Contains("tool_use", StringComparison.Ordinal))
                    turn.Stepped = true;
                else if (!turn.Stepped && Str(e, "type") == "content_block_delta" && e.TryGetProperty("delta", out var delta)
                    && Str(delta, "type") == "text_delta" && Str(delta, "text") is { Length: > 0 } text)
                    turn.Words?.Invoke(text);
                break;
            case "result":
                _current?.Done.TrySetResult(message);
                break;
        }
    }

    private void Ended(SpinoLineProcess process)
    {
        if (!ReferenceEquals(process, _process)) return;
        // Stopping twice in a row without one answer: this Claude Code doesn't take these arguments.
        if (++_failedStarts >= 2) Unusable = true;
        var why = process.Errors;
        _current?.Done.TrySetException(new IOException("Claude Code stopped" + (why.Length > 0 ? ": " + Shorten(why) : ".")));
    }

    private void Count(JsonElement result)
    {
        if (!result.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;
        long Of(string name) => usage.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt64() : 0;
        var read = Of("input_tokens") + Of("cache_read_input_tokens") + Of("cache_creation_input_tokens");
        // The result counts every round of the request; the talk's own size is about one round of it.
        var rounds = result.TryGetProperty("num_turns", out var n) && n.ValueKind == JsonValueKind.Number ? Math.Max(1, n.GetInt64()) : 1;
        _tokens = read / rounds;
        if (_model.Length > 0) SpinoUsage.Add(_model, read, Of("output_tokens"));
    }

    private void Stop()
    {
        var process = _process;
        _process = null;
        _talk.Forget();
        _tokens = 0;
        HasTools = false;
        process?.Dispose();
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
