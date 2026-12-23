using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Spino;

/// <summary>Calls Spino's tools. The real one talks MCP over stdio to spino-tools; tests use a fake.</summary>
public interface ISpinoTools : IAsyncDisposable
{
    /// <summary>Calls a tool and returns the JSON object it answered with.</summary>
    Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken);

    /// <summary>The tools on offer, for a model to choose from.</summary>
    Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpToolDescription>>([]);

    /// <summary>Ends what the tools are doing now, where they can be ended.</summary>
    void Stop() { }
}

/// <summary>Where spino-tools is installed and how to start it.</summary>
public static class SpinoLocator
{
    /// <summary>The Python that spino-tools/install.ps1 set up, or SPINO_PYTHON when set. Null when Spino's tools are not installed.</summary>
    public static string? FindPython(Func<string, string?>? environment = null, Func<string, bool>? exists = null, string? appFolder = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        exists ??= File.Exists;
        if (environment("SPINO_PYTHON") is { Length: > 0 } custom && exists(custom)) return custom;
        // The packaged T-Rex carries its own Python with spino-tools in it, so nothing has to be installed. The folder an earlier build
        // installed into (Turbino) still counts until install.ps1 has set up the new one.
        var candidates = new List<string> { BundledPython(appFolder ?? AppContext.BaseDirectory) };
        if (environment("LOCALAPPDATA") is { Length: > 0 } local)
            foreach (var name in new[] { "Trex", "Turbino" })
                candidates.Add(Path.Combine(local, name, "spino-tools", "venv", "Scripts", "python.exe"));
        if (environment("HOME") is { Length: > 0 } home)
            foreach (var name in new[] { "trex", "turbino" })
                candidates.Add(Path.Combine(home, ".local", "share", name, "spino-tools", "venv", "bin", "python"));
        return candidates.FirstOrDefault(exists);
    }

    /// <summary>Where the packaged T-Rex keeps its own Python: spino\python\python.exe next to T-Rex.</summary>
    public static string BundledPython(string appFolder) => Path.Combine(appFolder, "spino", "python", OperatingSystem.IsWindows() ? "python.exe" : "python");

    /// <summary>
    /// The MCP server spec that starts spino-tools with <paramref name="python"/>. With <paramref name="source"/> (the repository's
    /// spino-tools\src, when T-Rex runs from a checkout) Python loads the tools from there first, so a git pull reaches Spino at its
    /// next start even when the installed copy in the Python environment is older.
    /// </summary>
    public static McpServerSpec Spec(string python, string defaultCountryCode, string? source = null)
    {
        var environment = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(defaultCountryCode)) environment["SPINO_DEFAULT_COUNTRY_CODE"] = defaultCountryCode.Trim().TrimStart('+');
        if (!string.IsNullOrEmpty(source)) environment["PYTHONPATH"] = source;
        return new("spino", python, ["-m", "spino_tools"], environment);
    }

    /// <summary>
    /// spino-tools\src of the repository T-Rex was built from, found by walking up from T-Rex's own folder (bin\Debug\net10.0 sits
    /// a few levels below it); null for an installed package.
    /// </summary>
    public static string? SourceFolder(string? appFolder = null)
    {
        var folder = new DirectoryInfo(appFolder ?? AppContext.BaseDirectory);
        for (var i = 0; folder is not null && i < 8; i++, folder = folder.Parent)
        {
            var source = Path.Combine(folder.FullName, "spino-tools", "src");
            if (File.Exists(Path.Combine(source, "spino_tools", "__init__.py"))) return source;
        }
        return null;
    }

    /// <summary>What to tell the person when Spino's tools are not there. The Windows release carries them; a build from source sets them up.</summary>
    public static string InstallHint => OperatingSystem.IsWindows()
        ? "Spino's tools are missing. Install T-Rex again from its releases page, or when you run it from source: .\\start-trex.ps1"
        : "Spino controls Windows computers for now. On this computer use T-Rex: the switch is at the top of the sidebar.";
}

/// <summary>
/// spino-tools over MCP stdio. The process is started on the first call and kept running, so every later command answers at once;
/// if it stops, the next call starts it again. Calls are one at a time. While a call runs the tools say what they do (<see cref="Live"/>),
/// and they can be stopped at once (<see cref="Stop"/>) or told that the person spoke (<see cref="PersonSpoke"/>).
/// </summary>
public sealed class McpSpinoTools : ISpinoTools
{
    /// <summary>What starts a line of the error stream that is an event for T-Rex (spino_tools/live.py).</summary>
    internal const string LiveMark = "\u001eSPINO ";

    /// <summary>How long a stopped tool has to end by itself before the tools are restarted.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(1200);

    /// <summary>How long the tools may take to start: a Python that hangs before its first answer would hold every later call back.</summary>
    internal TimeSpan StartLimit { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Told when the tools' process was closed: the commands it was running ended with it, and it can't say so itself any more.</summary>
    private static readonly JsonElement Closed = JsonSerializer.SerializeToElement(new { kind = "closed" });

    private readonly IPlatformService _platform;
    private readonly ProcessRunner _runner;
    private readonly McpServerSpec _spec;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly EventWaitHandle? _stop, _spoke, _request;
    private McpSession? _session;
    private volatile Task? _running;
    private volatile int _opened;
    private int _stops;

    public McpSpinoTools(IPlatformService platform, ProcessRunner runner, McpServerSpec spec)
    {
        _platform = platform;
        _runner = runner;
        _spec = spec;
        if (!OperatingSystem.IsWindows()) return;
        var name = "Local\\TrexSpino-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8];
        _stop = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-stop");
        _spoke = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-spoke");
        _request = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-request");
        _spec = spec with { SecretEnvironment = new Dictionary<string, string>(spec.SecretEnvironment) { ["SPINO_SIGNALS"] = name } };
    }

    /// <summary>A step begun or done inside a call, or a command with its output as it comes. Background thread.</summary>
    public event Action<JsonElement>? Live;

    /// <summary>Stops the call that is running and every command still running, now. A tool that doesn't listen is ended with its process.</summary>
    public void Stop()
    {
        Interlocked.Increment(ref _stops);
        Signal(_stop);
        if (_running is not { IsCompleted: false } running) return;
        _ = Task.Run(async () =>
        {
            await Task.WhenAny(running, Task.Delay(Grace)).ConfigureAwait(false);
            // The call then fails with a closed connection, and the next one starts the tools again.
            if (!running.IsCompleted && ReferenceEquals(_running, running) && _session is { } stuck) await stuck.DisposeAsync().ConfigureAwait(false);
        });
    }

    /// <summary>The person said something: a long call hands over at its next step instead of holding their words back.</summary>
    public void PersonSpoke() { if (_running is { IsCompleted: false }) Signal(_spoke); }

    /// <summary>A new request of the person's begins: what the tools keep from the one before it no longer counts.</summary>
    public void NewRequest() => Signal(_request);

    /// <summary>The name the tools' signals start with, for tests.</summary>
    internal string Signals => _spec.SecretEnvironment.GetValueOrDefault("SPINO_SIGNALS") ?? "";

    private static void Signal(EventWaitHandle? signal)
    {
        try { signal?.Set(); }
        catch (ObjectDisposedException) { } // the tools were closed meanwhile
    }

    public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
    {
        // Counted before the wait: a stop while this call waits its turn, or for the tools to start, is about this call too.
        var stops = Volatile.Read(ref _stops);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        // The answer is always read to its end, so the connection stays in step; whoever stopped waiting for it doesn't wait.
        var call = RunAsync(tool, JsonSerializer.SerializeToElement(arguments), stops);
        _running = call;
        try { return await call.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = call.ContinueWith(ended => ended.Exception, TaskScheduler.Default);
            Stop();
            throw;
        }
    }

    private async Task<JsonElement> RunAsync(string tool, JsonElement arguments, int stops)
    {
        bool Stopped() => Volatile.Read(ref _stops) != stops;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                if (!Stopped()) await OpenAsync(CancellationToken.None).ConfigureAwait(false);
                // Stopped while it waited or while the tools were starting: the step never begins.
                if (Stopped()) throw new IOException("The person stopped this.");
                try { return SpinoReply.Payload(await _session!.CallAsync(tool, arguments, CancellationToken.None).ConfigureAwait(false)); }
                // The tool itself failed: that is its answer. The server is as it was, and nothing is done a second time.
                catch (McpToolFailedException failed) { return JsonSerializer.SerializeToElement(new { ok = false, error = failed.Reason }); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException || Stopped() && ex is InvalidOperationException)
                {
                    // The server stopped: the next call starts it again, and this one is repeated once, unless it was stopped on purpose.
                    await CloseAsync().ConfigureAwait(false);
                    if (attempt > 0 || Stopped() || ex is not IOException) throw new IOException(ex.Message, ex);
                }
            }
        }
        finally { _gate.Release(); }
    }

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        if (_session is not null) return;
        _stop?.Reset();
        _spoke?.Reset();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StartLimit);
        var opened = _opened;
        try
        {
            // What a closed process still had to say isn't heard any more.
            _session = await McpSession.OpenAsync(_platform, _runner, _spec, limit.Token, line => { if (opened == _opened) Heard(line); }, keepPrograms: true)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new IOException("Spino's tools did not get ready within " + StartLimit.TotalSeconds + " seconds."); }
        // Windows refused to run them (an antivirus, a policy).
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException("Spino's tools could not be started: " + ex.Message, ex); }
    }

    private async Task CloseAsync()
    {
        if (_session is not { } session) return;
        _session = null;
        _opened++;
        await session.DisposeAsync().ConfigureAwait(false);
        Live?.Invoke(Closed);
    }

    private void Heard(string line)
    {
        if (!line.StartsWith(LiveMark, StringComparison.Ordinal)) return;
        try
        {
            using var document = JsonDocument.Parse(line[LiveMark.Length..]);
            Live?.Invoke(document.RootElement.Clone());
        }
        catch (JsonException) { }
    }

    public async Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await OpenAsync(cancellationToken).ConfigureAwait(false);
            return _session!.Tools;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Starts the tools ahead of the first command, so that command answers without the start-up wait.</summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await OpenAsync(cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        Signal(_stop);
        await CloseAsync().ConfigureAwait(false);
        _stop?.Dispose();
        _spoke?.Dispose();
        _request?.Dispose();
        _gate.Dispose();
    }
}

/// <summary>Reads what a spino-tools call answered.</summary>
public static class SpinoReply
{
    /// <summary>The tool's JSON object from a JSON-RPC tools/call reply: structuredContent, or the JSON in the first text block.</summary>
    public static JsonElement Payload(string jsonRpcReply)
    {
        using var document = JsonDocument.Parse(jsonRpcReply);
        var root = document.RootElement;
        var result = root.TryGetProperty("result", out var inner) ? inner : root;
        if (result.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object)
            return structured.Clone();
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (block.TryGetProperty("type", out var type) && type.GetString() == "text" && block.TryGetProperty("text", out var text))
                {
                    try
                    {
                        using var parsed = JsonDocument.Parse(text.GetString() ?? "");
                        if (parsed.RootElement.ValueKind == JsonValueKind.Object) return parsed.RootElement.Clone();
                    }
                    catch (JsonException) { }
                    return JsonSerializer.SerializeToElement(new { ok = true, reply = text.GetString() ?? "" });
                }
        return JsonSerializer.SerializeToElement(new { ok = false, reply = "" });
    }
}
