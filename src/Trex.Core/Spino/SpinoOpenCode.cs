using System.Diagnostics;
using System.Net;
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
/// Spino's own line to the models the person has in OpenCode (its free models included), with none of T-Rex's agent setup: one
/// OpenCode server that Spino starts and keeps running, an agent of Spino's own ("spino") whose only prompt is Spino's, with every
/// OpenCode tool switched off and no plan or build mode. Each turn is one call to the model on a fresh session that is deleted
/// right after, so nothing collects in the person's OpenCode history. The server listens on this computer only, behind a password
/// made at start.
/// </summary>
public sealed class SpinoOpenCode : IAsyncDisposable
{
    /// <summary>The name of Spino's agent inside OpenCode.</summary>
    public const string AgentName = "spino";

    private readonly string _executable;
    private readonly string _folder;
    private readonly TrexLog? _log;
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly HttpClient _http;
    private Process? _process;
    private Uri? _base;
    private string _password = "";

    /// <summary>OpenCode's major version (2 hands runs to a background service and needs --standalone for this run's own settings).</summary>
    private readonly int _major;
    private volatile bool _serverUnusable;

    /// <summary>How the last answer came: "server" (Spino's own OpenCode server) or "run" (one OpenCode run per request).</summary>
    public string LastRoute { get; private set; } = "";

    public SpinoOpenCode(string executable, string folder, TrexLog? log = null, HttpMessageHandler? handler = null, int major = 0,
        Trex.Core.Runtime.ProcessRunner? runner = null)
    {
        _runner = runner;
        _major = major;
        _executable = executable;
        _folder = folder;
        _log = log;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false }, disposeHandler: handler is null) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private readonly Trex.Core.Runtime.ProcessRunner? _runner;

    /// <summary>
    /// Points <paramref name="start"/> at <paramref name="executable"/> with <paramref name="arguments"/>. An npm install puts a .cmd shim on
    /// Windows: it is run the way T-Rex runs every agent (straight through Node or the program the shim names, else cmd.exe with the
    /// whole line quoted), so a folder with a space in its name ("Author Software") works. cmd.exe was given the path unquoted before,
    /// and stopped at the space.
    /// </summary>
    public static void Launch(ProcessStartInfo start, string executable, IReadOnlyList<string> arguments, Trex.Core.Runtime.ProcessRunner? runner)
    {
        if (OperatingSystem.IsWindows() && Path.GetExtension(executable).ToLowerInvariant() is ".cmd" or ".bat")
        {
            if (runner is not null)
            {
                var target = runner.ResolveLaunchTarget(executable, arguments);
                start.FileName = target.FileName;
                if (target.RawArguments is not null) start.Arguments = target.RawArguments;
                else foreach (var argument in target.Arguments) start.ArgumentList.Add(argument);
                return;
            }
            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.Arguments = CmdArguments(executable, arguments);
            return;
        }
        start.FileName = executable;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
    }

    /// <summary>
    /// cmd.exe's arguments for running a batch file: "/d /s /c" and the whole line in one more pair of quotes, each part quoted, so cmd
    /// keeps a path with spaces, brackets or any letters (Arabic too) whole and treats &amp; ( ) inside quotes as plain text.
    /// </summary>
    public static string CmdArguments(string executable, IReadOnlyList<string> arguments) =>
        "/d /s /c \"" + string.Join(' ', new[] { executable }.Concat(arguments).Select(CmdQuote)) + "\"";

    private static string CmdQuote(string value) => value.Length > 0 && value.IndexOfAny([' ', '\t', '&', '(', ')', '^', '|', '<', '>', ',', ';', '=']) < 0
        ? value : "\"" + value + "\"";

    /// <summary>Test seam: a server that is already running (no process is started).</summary>
    public static SpinoOpenCode Attached(Uri address, string password, HttpMessageHandler? handler = null)
    {
        var client = new SpinoOpenCode("", "", null, handler) { _base = address, _password = password };
        return client;
    }

    /// <summary>Whether the server is up (or attached).</summary>
    public bool Running => _base is not null && (_process is null || !_process.HasExited);

    /// <summary>
    /// OpenCode's own tools, all off for Spino's agent: it works only through Spino's tools (the "spino" MCP server), never on files or
    /// with commands.
    /// </summary>
    public static readonly string[] BuiltInTools =
        ["bash", "edit", "write", "read", "grep", "glob", "list", "patch", "multiedit", "todowrite", "todoread", "webfetch", "websearch", "task", "skill", "lsp", "codesearch"];

    /// <summary>Spino's tools, served to OpenCode as the "spino" MCP server; null until the app has them.</summary>
    public McpServerSpec? Tools { get; set; }

    /// <summary>Whatever agent ends up answering, it may not edit files or run commands with OpenCode's own tools.</summary>
    internal const string NothingOfItsOwn = """{"edit":"deny","bash":"deny","shell":"deny","webfetch":"deny"}""";

    private McpServerSpec? _startedWith;

    private static bool Same(McpServerSpec? a, McpServerSpec? b) =>
        a is null ? b is null : b is not null && a.Name == b.Name && a.Command == b.Command && a.Arguments.SequenceEqual(b.Arguments)
            && a.SecretEnvironment.Count == b.SecretEnvironment.Count && a.SecretEnvironment.All(pair => b.SecretEnvironment.TryGetValue(pair.Key, out var v) && v == pair.Value);

    /// <summary>
    /// The configuration Spino adds on top of the person's own OpenCode settings: its own agent, whose only tools are Spino's (from
    /// <paramref name="tools"/>), with OpenCode's file and command tools off. It is never OpenCode's "plan" or "build" agent.
    /// </summary>
    public static string Config(McpServerSpec? tools = null, string? prompt = null)
    {
        var off = new JsonObject();
        foreach (var name in BuiltInTools) off[name] = false;
        var config = new JsonObject
        {
            ["agent"] = new JsonObject
            {
                [AgentName] = new JsonObject
                {
                    ["mode"] = "primary",
                    ["description"] = "Spino, T-Rex's fast voice and computer-control mode (used by T-Rex only).",
                    ["prompt"] = prompt ?? "You are Spino. Follow the system instructions exactly and act at once.",
                    ["tools"] = off,
                    ["permission"] = new JsonObject { ["edit"] = "deny", ["bash"] = "deny", ["webfetch"] = "deny" },
                },
                // OpenCode names each new session with a second call to the model: Spino's sessions don't need a name, and it costs time.
                ["title"] = new JsonObject { ["disable"] = true },
            },
            ["autoupdate"] = false,
            ["share"] = "disabled",
        };
        if (tools is { IsRemote: true })
            config["mcp"] = new JsonObject { [tools.Name] = Trex.Core.Connections.ControlBridgeConfig.OpenCodeRemoteEntry(tools) };
        else if (tools is not null)
        {
            var command = new JsonArray { tools.Command };
            foreach (var argument in tools.Arguments) command.Add(argument);
            var environment = new JsonObject();
            foreach (var (key, value) in tools.SecretEnvironment) environment[key] = value;
            config["mcp"] = new JsonObject
            {
                [tools.Name] = new JsonObject { ["type"] = "local", ["command"] = command, ["environment"] = environment, ["enabled"] = true },
            };
        }
        return config.ToJsonString();
    }

    /// <summary>Starts the server if it isn't running. Safe to call often; the first call takes a few seconds.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Running && Same(_startedWith, Tools) || _serverUnusable || _major >= 2 || _detectedMajor >= 2) return;
        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A server started before Spino's tools were ready doesn't have them: it starts again with them.
            if (Running && Same(_startedWith, Tools)) return;
            Stop();
            _startedWith = Tools;
            Directory.CreateDirectory(_folder);
            var port = FreePort();
            _password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var start = new ProcessStartInfo
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _folder,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            };
            Launch(start, _executable, ["serve", "--hostname", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)], _runner);
            start.Environment["OPENCODE_SERVER_PASSWORD"] = _password;
            start.Environment["OPENCODE_CONFIG_CONTENT"] = Config(Tools);
            var process = Process.Start(start) ?? throw new InvalidOperationException("OpenCode didn't start.");
            var said = new StringBuilder();
            void Keep(string? line) { if (line is { Length: > 0 }) lock (said) { if (said.Length < 4000) said.AppendLine(line.Trim()); } }
            process.OutputDataReceived += (_, e) => Keep(e.Data);
            process.ErrorDataReceived += (_, e) => Keep(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            _base = new Uri($"http://127.0.0.1:{port}/");
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(25))
            {
                if (process.HasExited)
                {
                    process.WaitForExit();   // the last lines it printed
                    string output;
                    lock (said) output = said.ToString().Trim();
                    _log?.Write("spino_opencode_exit", new { code = process.ExitCode, output = Shorten(output) });
                    throw new InvalidOperationException("OpenCode stopped while starting (exit code " + process.ExitCode + ")"
                        + (output.Length > 0 ? ": " + Shorten(LastLine(output)) : "."));
                }
                try
                {
                    // Each look is short: a server still busy getting ready (OpenCode fetches its model list on start) is asked again,
                    // instead of one look waiting for minutes.
                    using var look = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    look.CancelAfter(TimeSpan.FromSeconds(3));
                    using var check = Request(HttpMethod.Get, "config");
                    using var answer = await _http.SendAsync(check, look.Token).ConfigureAwait(false);
                    if (answer.IsSuccessStatusCode)
                    {
                        if (!await HasSpinoAgentAsync(cancellationToken).ConfigureAwait(false))
                            throw new InvalidOperationException("OpenCode's server didn't take Spino's settings (OpenCode " + _major + ").");
                        ToolsStatus = await McpStatusAsync(cancellationToken).ConfigureAwait(false);
                        _log?.Write("spino_opencode_started", new { ms = clock.ElapsedMilliseconds, tools = ToolsStatus });
                        // OpenCode reads its list of providers and models on first use: ask for it now, so the first request doesn't wait for it.
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var warm = Request(HttpMethod.Get, "config/providers");
                                using var _ = await _http.SendAsync(warm, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException) { }
                        });
                        return;
                    }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
            throw new TimeoutException("OpenCode's server didn't get ready within 25 seconds.");
        }
        catch (Exception ex)
        {
            // A server that won't start here won't start next time either: requests go one OpenCode run at a time instead.
            if (ex is not OperationCanceledException) _serverUnusable = true;
            Stop();
            throw;
        }
        finally { _starting.Release(); }
    }

    /// <summary>
    /// What Spino's own OpenCode server says of Spino's tools when it started: "connected", "failed: …" with OpenCode's reason, or "" when it
    /// couldn't tell (or wasn't given them).
    /// </summary>
    public string ToolsStatus { get; private set; } = "";

    /// <summary>True when the request just answered went through Spino's own server and that server had Spino's tools connected.</summary>
    public bool AnsweredWithTools => LastRoute == "server" && ToolsStatus == "connected";

    private async Task<string> McpStatusAsync(CancellationToken cancellationToken)
    {
        if (Tools is null) return "";
        try
        {
            using var request = Request(HttpMethod.Get, "mcp");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var answer = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return "";
            return McpStatus(await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), Tools.Name);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested) { return ""; }
    }

    /// <summary>From OpenCode's GET /mcp: "connected", "failed: reason", another status as it is, or "" when the server isn't listed.</summary>
    public static string McpStatus(string json, string server)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(server, out var entry)
            || entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("status", out var status)) return "";
        var text = status.GetString() ?? "";
        if (text == "failed" && entry.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String) text += ": " + Shorten(error.GetString() ?? "");
        return text;
    }

    private async Task<bool> HasSpinoAgentAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(HttpMethod.Get, "agent");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var answer = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) return true;   // no list to check: the first request will tell
            using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return document.RootElement.ValueKind != JsonValueKind.Array
                || document.RootElement.EnumerateArray().Any(agent => agent.TryGetProperty("name", out var name) && name.GetString() == AgentName);
        }
        catch (JsonException) { return true; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return true; }
    }

    /// <summary>
    /// Asks one model once: Spino's instructions as the system message, <paramref name="text"/> as the person's message. The model is
    /// OpenCode's "provider/model" id. It runs Spino's agent, whose tools are Spino's (it acts in its own loop and the text it ends with
    /// comes back). Routes, fastest first: Spino's own OpenCode server; one OpenCode run with Spino's agent; on OpenCode 2 with a model
    /// from a provider the person set up, <paramref name="other"/> (OpenCode started the way T-Rex starts it, with Spino's tools: it
    /// never gets the "plan" agent). A model's own error is reported as it is, never retried with another model.
    /// </summary>
    public async Task<string> AskAsync(string model, string system, string text, CancellationToken cancellationToken,
        Func<string, string, CancellationToken, Task<string>>? other = null)
    {
        var major = await MajorAsync(cancellationToken).ConfigureAwait(false);
        if (!_serverUnusable && _executable.Length > 0 && major < 2)
        {
            try
            {
                var answer = await AskServerAsync(model, system, text, cancellationToken).ConfigureAwait(false);
                LastRoute = "server";
                return answer;
            }
            catch (Exception ex) when (ex is ServerProblem or HttpRequestException or TimeoutException or System.ComponentModel.Win32Exception
                || (ex is InvalidOperationException && ex.Message.StartsWith("OpenCode", StringComparison.Ordinal)))
            {
                _serverUnusable = true;
                _log?.Error("spino_opencode_server_unusable", ex);
                Stop();
            }
        }
        if (_executable.Length == 0) return await AskServerAsync(model, system, text, cancellationToken).ConfigureAwait(false);
        // OpenCode 2's private server (--standalone) knows only OpenCode's own models; a provider the person set up is reached through
        // the shared service, started the way T-Rex starts it, with Spino's tools.
        if (major >= 2 && !model.StartsWith("opencode/", StringComparison.Ordinal) && other is not null)
        {
            var answer = await other(system, text, cancellationToken).ConfigureAwait(false);
            LastRoute = "shared";
            return answer;
        }
        if (_runUnusable && other is not null)
        {
            var viaTrex = await other(system, text, cancellationToken).ConfigureAwait(false);
            LastRoute = "trex";
            return viaTrex;
        }
        try
        {
            var reply = await RunOnceAsync(model, system + "\n\n" + text, major, cancellationToken).ConfigureAwait(false);
            LastRoute = "run";
            return reply;
        }
        catch (Exception ex) when (other is not null && !cancellationToken.IsCancellationRequested
            && ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception
            // The model's service said no (a model that's gone, a limit): that is the answer, said as it is. Only an OpenCode that won't run
            // at all goes the other way.
            && !ex.Message.StartsWith("The model failed: ", StringComparison.Ordinal))
        {
            // OpenCode itself won't start here: the request goes the way T-Rex runs OpenCode, still with Spino's tools and never "plan".
            _log?.Error("spino_opencode_run_failed", ex);
            _runUnusable = true;
            var answer = await other(system, text, cancellationToken).ConfigureAwait(false);
            LastRoute = "trex";
            return answer;
        }
    }

    private int _detectedMajor;
    private bool _runUnusable;

    /// <summary>Test seam: skip the server, so each request is one <c>opencode run</c>.</summary>
    internal bool ServerOffForTests { set => _serverUnusable = value; }

    /// <summary>OpenCode's major version: as T-Rex detected it, or asked once of OpenCode itself when T-Rex didn't say.</summary>
    internal async Task<int> MajorAsync(CancellationToken cancellationToken)
    {
        if (_major > 0) return _major;
        if (_detectedMajor > 0 || _executable.Length == 0) return Math.Max(1, _detectedMajor);
        try
        {
            var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            Launch(start, _executable, ["--version"], _runner);
            using var process = Process.Start(start);
            if (process is null) return _detectedMajor = 1;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            _detectedMajor = OpenCodeAdapter.MajorVersion(output) ?? 1;
        }
        catch (Exception ex) when (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested || ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        { _detectedMajor = 1; }
        return _detectedMajor;
    }

    /// <summary>The server answered with an error of its own (not the model's): the server route is set aside.</summary>
    private sealed class ServerProblem(string message) : Exception(message);

    /// <summary>One OpenCode run with Spino's agent and the chosen model; the text of its answer.</summary>
    private async Task<string> RunOnceAsync(string model, string prompt, int major, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_folder);
        var start = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _folder,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            // Written as UTF-8: in the computer's own code page every Arabic letter reached the model as a question mark.
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        Launch(start, _executable, RunArguments(model, major), _runner);
        start.Environment["OPENCODE_CONFIG_CONTENT"] = Config(Tools);
        start.Environment["OPENCODE_PERMISSION"] = NothingOfItsOwn;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("OpenCode didn't start.");
        // The prompt goes in through standard input: no length limit and nothing for a command shell to read.
        await process.StandardInput.WriteAsync(prompt).ConfigureAwait(false);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        // OpenCode retries a failing model in silence, with longer and longer waits, and prints nothing until it gives up: its log on the
        // error stream is the only sign. The first failure ends the run, with the model service's own words.
        using var failed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var failure = "";
        var errorText = new StringBuilder();
        var errors = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(failed.Token).ConfigureAwait(false) is { } line)
            {
                lock (errorText) errorText.AppendLine(line);
                if (StreamError(line) is { Length: > 0 } why && failure.Length == 0) { failure = why; await failed.CancelAsync().ConfigureAwait(false); }
            }
        }, CancellationToken.None);
        try { await process.WaitForExitAsync(failed.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (failure.Length > 0 && !cancellationToken.IsCancellationRequested) throw new InvalidOperationException("The model failed: " + failure);
            throw;
        }
        try { await errors.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException) { }
        var printed = await output.ConfigureAwait(false);
        var (text, error) = ReadRun(printed);
        if (text.Length > 0) return text;
        string logged;
        lock (errorText) logged = errorText.ToString();
        var problem = error.Length > 0 ? error : failure.Length > 0 ? failure : Shorten(string.Join('\n', logged.Split('\n').Where(line => !line.StartsWith("timestamp=", StringComparison.Ordinal))).Trim());
        // Its own log lines were set aside above; when they are all there is, the last error they name is the reason.
        if (problem.Length == 0) problem = LoggedError(logged);
        // Nothing on its error stream: what it printed is the only clue (a usage message, a refused option), so it is passed on.
        if (problem.Length == 0 && printed.Trim().Length > 0) problem = Shorten(printed.Trim());
        // OpenCode gives this vague line when it can't use the model at all (a model it no longer lists, a provider not signed in).
        if (problem.StartsWith("Unexpected server error", StringComparison.Ordinal))
            problem = "OpenCode couldn't run " + model + ". Check that it still shows in OpenCode's model list and its provider is signed in.";
        // An error from the model's service is the model's answer; anything else is OpenCode itself not running.
        if (error.Length > 0 || failure.Length > 0) throw new InvalidOperationException("The model failed: " + problem);
        throw new InvalidOperationException("OpenCode couldn't run: " + (problem.Length > 0 ? problem : "it gave no answer (exit code " + process.ExitCode + ")."));
    }

    /// <summary>The last error OpenCode's own log lines name (error.error=, error=, or the message of an ERROR line), or "".</summary>
    public static string LoggedError(string logged)
    {
        var last = "";
        foreach (var raw in logged.Split('\n'))
        {
            var line = System.Text.RegularExpressions.Regex.Replace(raw, "\u001b\\[[0-9;]*m", "").Trim();
            if (line.Length == 0) continue;
            if (!line.StartsWith("timestamp=", StringComparison.Ordinal)) { last = line; continue; }
            if (!line.Contains("level=ERROR", StringComparison.Ordinal)) continue;
            foreach (var key in new[] { "error.error=\"", "error=\"", "message=\"" })
            {
                var at = line.IndexOf(key, StringComparison.Ordinal);
                if (at < 0) continue;
                var text = line[(at + key.Length)..];
                var end = text.IndexOf("\" ", StringComparison.Ordinal);
                if (end < 0) end = text.LastIndexOf('"');
                if (end >= 0) text = text[..end];
                if (text.Length > 0) { last = text; break; }
            }
        }
        foreach (var prefix in new[] { "AI_APICallError: ", "AI_RetryError: ", "Error: " })
            if (last.StartsWith(prefix, StringComparison.Ordinal)) last = last[prefix.Length..];
        return Shorten(last.Trim());
    }

    /// <summary>
    /// The model service's error from one of OpenCode's log lines ("stream error … error.error=\"AI_APICallError: …\""), or null for any
    /// other line.
    /// </summary>
    public static string? StreamError(string line)
    {
        if (!line.Contains("message=\"stream error\"", StringComparison.Ordinal)) return null;
        var at = line.IndexOf("error.error=\"", StringComparison.Ordinal);
        if (at < 0) return "the model's service failed.";
        var text = line[(at + "error.error=\"".Length)..];
        var end = text.LastIndexOf('"');
        if (end >= 0) text = text[..end];
        foreach (var prefix in new[] { "AI_APICallError: ", "AI_RetryError: ", "Error: " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text[prefix.Length..];
        var cause = text.IndexOf(" (cause:", StringComparison.Ordinal);
        if (cause > 0) text = text[..cause];
        return Shorten(text.Trim());
    }

    /// <summary>The arguments of one OpenCode run with Spino's agent.</summary>
    public static IReadOnlyList<string> RunArguments(string model, int major)
    {
        // Its errors go to the error stream as they happen (OpenCode otherwise retries a failing model without a word).
        // OpenCode 1 takes the level in capitals, OpenCode 2 only in lower case.
        var args = new List<string> { "run", "--format", "json", "--print-logs", "--log-level", major >= 2 ? "error" : "ERROR" };
        // OpenCode 2 runs everything in a background service that never reads this run's settings; --standalone gives the run a private
        // server that does (Spino's agent and tools). It is never OpenCode's "plan" agent, which only writes plans and refuses to act.
        if (major >= 2) args.Add("--standalone");
        args.AddRange(["--model", model, "--agent", AgentName]);
        return args;
    }

    /// <summary>The text of an OpenCode run's JSON events, and the error it reported if it gave none.</summary>
    public static (string Text, string Error) ReadRun(string output)
    {
        var text = new StringBuilder();
        var error = "";
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim().TrimStart('\uFEFF');
            if (!trimmed.StartsWith('{')) continue;
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                var root = document.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                if (root.TryGetProperty("part", out var part) && part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("type", out var partType) && partType.GetString() == "text" && part.TryGetProperty("text", out var words))
                    text.Append(words.GetString());
                else if (type == "text" && root.TryGetProperty("text", out var plain) && plain.ValueKind == JsonValueKind.String)
                    text.Append(plain.GetString());
                if (type.Contains("error", StringComparison.OrdinalIgnoreCase) || type.StartsWith("provider.", StringComparison.Ordinal))
                    error = Message(root) is { Length: > 0 } message ? message : type;
            }
            catch (JsonException) { }
        }
        return (text.ToString().Trim(), error);
    }

    private static string Message(JsonElement root)
    {
        if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) return m.GetString() ?? "";
        foreach (var name in new[] { "error", "data" })
            if (root.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Object && Message(inner) is { Length: > 0 } found) return found;
        return "";
    }

    private async Task<string> AskServerAsync(string model, string system, string text, CancellationToken cancellationToken)
    {
        await StartAsync(cancellationToken).ConfigureAwait(false);
        var (provider, id) = SplitModel(model);
        string session;
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        opening.CancelAfter(TimeSpan.FromSeconds(15));
        using (var create = Request(HttpMethod.Post, "session", new JsonObject { ["title"] = "Spino" }))
        using (var created = await SendOrProblemAsync(create, opening.Token, cancellationToken, "OpenCode didn't open a session within 15 seconds.").ConfigureAwait(false))
        {
            if (!created.IsSuccessStatusCode) throw new ServerProblem("OpenCode couldn't open a session (" + (int)created.StatusCode + ").");
            using var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            session = document.RootElement.GetProperty("id").GetString() ?? throw new InvalidOperationException("OpenCode gave no session.");
        }
        try
        {
            var body = new JsonObject
            {
                ["agent"] = AgentName,
                ["model"] = new JsonObject { ["providerID"] = provider, ["modelID"] = id },
                ["system"] = system,
                ["parts"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
            };
            using var ask = Request(HttpMethod.Post, "session/" + Uri.EscapeDataString(session) + "/message", body);
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var sending = _http.SendAsync(ask, waiting.Token);
            // OpenCode retries a failing model in silence; its session status says so, with the service's own words. The first retry ends
            // the request: the person hears why now, not after minutes of nothing.
            while (await Task.WhenAny(sending, Task.Delay(400, cancellationToken)).ConfigureAwait(false) != sending)
            {
                if (await RetryingAsync(session, cancellationToken).ConfigureAwait(false) is not { } why) continue;
                await waiting.CancelAsync().ConfigureAwait(false);
                try
                {
                    using var abort = Request(HttpMethod.Post, "session/" + Uri.EscapeDataString(session) + "/abort", new JsonObject());
                    using var _ = await _http.SendAsync(abort, new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
                throw new InvalidOperationException("The model failed: " + why);
            }
            using var answer = await sending.ConfigureAwait(false);
            var raw = await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!answer.IsSuccessStatusCode) throw new ServerProblem("OpenCode answered " + (int)answer.StatusCode + ": " + Shorten(raw));
            return ReadText(raw);
        }
        finally
        {
            // Spino's sessions don't stay in the person's OpenCode history.
            _ = Task.Run(async () =>
            {
                try
                {
                    using var delete = Request(HttpMethod.Delete, "session/" + Uri.EscapeDataString(session));
                    using var _ = await _http.SendAsync(delete, new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException) { }
            });
        }
    }

    /// <summary>Sends a request; when <paramref name="limit"/> runs out (and the caller didn't cancel) it is a server problem with that message.</summary>
    private async Task<HttpResponseMessage> SendOrProblemAsync(HttpRequestMessage request, CancellationToken limit, CancellationToken caller, string late)
    {
        try { return await _http.SendAsync(request, limit).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested) { throw new ServerProblem(late); }
    }

    /// <summary>The service's error when OpenCode is retrying the session's model, or null while it is working normally.</summary>
    private async Task<string?> RetryingAsync(string session, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(HttpMethod.Get, "session/status", null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return RetryMessage(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), session);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested) { return null; }
    }

    /// <summary>From OpenCode's GET /session/status: the retry message of <paramref name="session"/>, or null when it isn't retrying.</summary>
    public static string? RetryMessage(string statusJson, string session)
    {
        using var document = JsonDocument.Parse(statusJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(session, out var status)
            || status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("type", out var type) || type.GetString() != "retry") return null;
        var message = status.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
        return Shorten(message.Length > 0 ? message : "the model's service keeps failing.");
    }

    /// <summary>The model's words from OpenCode's answer; an error OpenCode reports becomes an exception with its message.</summary>
    public static string ReadText(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        if (root.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.Object)
        {
            var message = error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("message", out var m)
                ? m.GetString() : error.TryGetProperty("name", out var name) ? name.GetString() : "";
            throw new InvalidOperationException("The model failed: " + message);
        }
        var text = new StringBuilder();
        if (root.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("type", out var type) && type.GetString() == "text" && part.TryGetProperty("text", out var t))
                    text.Append(t.GetString());
        return text.ToString().Trim();
    }

    /// <summary>"opencode/deepseek-v4.1-flash-free" → ("opencode", "deepseek-v4.1-flash-free"). A bare id is OpenCode's own.</summary>
    public static (string Provider, string Model) SplitModel(string model)
    {
        var slash = model.IndexOf('/');
        return slash <= 0 ? ("opencode", model) : (model[..slash], model[(slash + 1)..]);
    }

    private HttpRequestMessage Request(HttpMethod method, string path, JsonNode? body = null)
    {
        var request = new HttpRequestMessage(method, new Uri(_base!, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + _password)));
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string LastLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } lines
        ? lines.LastOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? lines[^1] : text;

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    private void Stop()
    {
        if (_process is { } process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            process.Dispose();
        }
        _process = null;
        if (_executable.Length > 0) _base = null;
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
