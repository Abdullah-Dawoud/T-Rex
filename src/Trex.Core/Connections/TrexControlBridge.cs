using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

/// <summary>The user's permission switches a control tool needs. Full Access never stands in for any of them.</summary>
[Flags]
public enum ControlRequirement
{
    None = 0,
    /// <summary>Permissions: Browser.</summary>
    Browser = 1,
    /// <summary>Permissions: Network (reaching an address that is not on this computer).</summary>
    Network = 2,
    /// <summary>Permissions: Run commands, the command approval policy, and Full Access's shell-command effect.</summary>
    RunCommands = 4,
}

/// <summary>The current state of the switches, read at every call. Each value must already combine every user and project setting that applies.</summary>
public sealed record ControlPermissions(bool Browser, bool Network, bool RunCommands)
{
    public static ControlPermissions None { get; } = new(false, false, false);

    public bool Allows(ControlRequirement required) =>
        (!required.HasFlag(ControlRequirement.Browser) || Browser)
        && (!required.HasFlag(ControlRequirement.Network) || Network)
        && (!required.HasFlag(ControlRequirement.RunCommands) || RunCommands);

    /// <summary>
    /// The switches for one grant. Browser needs Browser; other computers need Network (or the grant's every-call tools) and never pass under Local only
    /// routing; the terminal needs the grant's shell-command effect. The window and each request use this with their own grant.
    /// </summary>
    public static ControlPermissions For(Trex.Core.Settings.TrexSettings settings, bool safeMode, Trex.Core.Orchestration.FullAccessPolicy access)
    {
        var everyCall = access.Allows(Trex.Core.Orchestration.AccessEffect.SameToolsEveryCall);
        return new ControlPermissions(
            Browser: !safeMode && settings.Permissions.Browser,
            Network: !safeMode && (settings.Permissions.Network || everyCall) && settings.Routing != Trex.Core.Settings.RoutingPreset.LocalOnly,
            RunCommands: !safeMode && access.Allows(Trex.Core.Orchestration.AccessEffect.ShellCommands));
    }

    public static string Describe(ControlRequirement missing) => string.Join(", ", new[]
    {
        missing.HasFlag(ControlRequirement.Browser) ? "Browser" : null,
        missing.HasFlag(ControlRequirement.Network) ? "Network" : null,
        missing.HasFlag(ControlRequirement.RunCommands) ? "Run commands" : null,
    }.OfType<string>());
}

/// <summary>
/// What one request's control calls are checked and resolved against, captured when the request starts: its own project, and its own switches and
/// Full Access read live. A request parked in one project never borrows the project or the grant of whatever is on screen when it calls.
/// </summary>
public sealed record ControlContext(string Project, Func<ControlPermissions> Permissions, Func<bool> FullAccess)
{
    /// <summary>The id of the session this request is writing, set once the request exists. Thread tools use it to find the chat the call belongs to.</summary>
    public Func<string>? SessionId { get; set; }
}

/// <summary>One tool an agent can call to control T-Rex itself (the side panel, its browser, terminal, file viewer and installers).</summary>
public sealed record ControlTool(string Name, string Description, object Properties, string[] Required, Func<JsonElement, CancellationToken, Task<object?>> Handler)
{
    /// <summary>Switches checked by the bridge before the handler runs. Handlers check again at the operation itself.</summary>
    public ControlRequirement Requires { get; init; }

    internal object Definition => new { name = Name, description = Description, inputSchema = new { type = "object", properties = Properties, required = Required, additionalProperties = false } };
}

/// <summary>
/// The built-in "trex_control" MCP server. Agents see an ordinary stdio server (T-Rex starts itself with <see cref="RelayFlag"/>); the relay forwards to a
/// named pipe that only this Windows user can open, served by the running T-Rex app. Every tool runs inside T-Rex, where the user can watch it.
/// </summary>
public sealed partial class TrexControlBridge : IAsyncDisposable
{
    public const string RelayFlag = "--trex-control-relay";
    public const string ServerName = "trex_control";
    private const string PipeVariable = "TREX_CONTROL_PIPE";
    private const string PipePrefix = "tc-";
    /// <summary>Per-bridge secret the relay sends first. Passed only in the relay's own process environment, never on a command line or in a file.</summary>
    internal const string TokenVariable = "TREX_CONTROL_TOKEN";
    /// <summary>A file outside the project that holds the token, for agents that read their servers from a project file (ControlBridgeConfig).</summary>
    internal const string TokenFileVariable = "TREX_CONTROL_TOKEN_FILE";
    private readonly string _pipeName = PipePrefix + Guid.NewGuid().ToString("N");
    private readonly string _token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private readonly CancellationTokenSource _stop = new();
    private readonly IReadOnlyList<ControlTool> _tools;
    private readonly Func<ControlPermissions>? _permissions;
    /// <summary>Per-request tokens (<see cref="Lease"/>) and the context each one stands for. The oldest expire first.</summary>
    private readonly Dictionary<string, (ControlContext Context, bool OpenOnly)> _leases = new(StringComparer.Ordinal);
    private readonly Queue<string> _leaseOrder = new();
    private const int MaxLeases = 256;
    private static readonly AsyncLocal<ControlContext?> Current = new();
    private readonly Task _accept;
    private int _disposed;

    /// <summary>Raised for every call (tool name, short summary, whether it worked) so the Activity view can show what an agent did.</summary>
    public event Action<string, string, bool>? Audited;

    /// <summary>Raised when an agent's relay has connected with the right token (it is about to list and call the tools).</summary>
    public event Action? Connected;

    /// <param name="permissions">The user's current switches, read at every call. Null denies every tool that needs a switch.</param>
    public TrexControlBridge(IEnumerable<ControlTool> tools, Func<ControlPermissions>? permissions = null)
    {
        _tools = tools.ToList();
        _permissions = permissions;
        Spec = RelaySpec(new Dictionary<string, string> { [PipeVariable] = _pipeName, [TokenVariable] = _token });
        _accept = AcceptAsync();
    }

    /// <summary>The window's own server definition: calls through it are checked against the project and grant on screen.</summary>
    public McpServerSpec Spec { get; }

    /// <summary>
    /// The server definition for one request: the same pipe, with a token of its own that the bridge maps to that request's context. A relay that
    /// presents it is served with the request's project and switches, whatever is on screen. A request whose token expired has its calls refused.
    /// </summary>
    /// <param name="openOnly">
    /// Only <see cref="ReadOnlyTools"/>, the ones no call of which is ever put to the person: safe to hand to an agent as ordinary tools of its
    /// own. The bridge neither lists nor runs any other tool for that token.
    /// </param>
    public McpServerSpec Lease(ControlContext context, bool openOnly = false)
    {
        var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        lock (_leases)
        {
            _leases[token] = (context, openOnly);
            _leaseOrder.Enqueue(token);
            while (_leaseOrder.Count > MaxLeases) _leases.Remove(_leaseOrder.Dequeue());
        }
        return RelaySpec(new Dictionary<string, string> { [PipeVariable] = _pipeName, [TokenVariable] = token });
    }

    /// <summary>The request a running tool call belongs to, or null for a call through the window's own definition. Read it before leaving the calling thread.</summary>
    public static ControlContext? CallContext => Current.Value;

    /// <summary>Every tool the app offers. Providers that need an explicit allow rule per tool (Antigravity: "mcp(server/tool)") are given exactly these and nothing broader.</summary>
    public static readonly string[] KnownTools =
    [
        "panel_open", "panel_close", "browser_open", "browser_search", "browser_read", "browser_look", "browser_click", "browser_type", "browser_key", "browser_scroll", "browser_close", "file_open", "terminal_run",
        "ability_find", "skill_load", "computer_info", "tools_list", "tool_status", "tool_install", "install_request", "skills_list",
        "chat_read", "thread_start", "thread_list", "thread_result", "thread_send", "thread_peek",
        "connection_status", "connection_retry",
    ];

    /// <summary>What opening or reading an address needs: Browser always, and Network unless the address is on this computer.</summary>
    public static ControlRequirement ForAddress(Uri? address) =>
        ControlRequirement.Browser | (address is { IsLoopback: true } ? ControlRequirement.None : ControlRequirement.Network);

    /// <summary>The switches as they are now. A failure to read them counts as every switch off.</summary>
    public ControlPermissions CurrentPermissions() => CurrentPermissions(null);

    /// <summary>The switches of the request the call belongs to, or of the window when <paramref name="context"/> is null.</summary>
    public ControlPermissions CurrentPermissions(ControlContext? context)
    {
        try { return (context is not null ? context.Permissions() : _permissions?.Invoke()) ?? ControlPermissions.None; }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return ControlPermissions.None; }
    }

    /// <summary>Throws when a switch the operation needs is off. Handlers call it at the operation boundary, after any wait.</summary>
    public void Demand(ControlRequirement required) => Demand(required, CallContext);

    /// <summary>As <see cref="Demand(ControlRequirement)"/>, for the request the handler captured before it moved to the UI thread.</summary>
    public void Demand(ControlRequirement required, ControlContext? context)
    {
        var current = CurrentPermissions(context);
        if (current.Allows(required)) return;
        var missing = required & ~((current.Browser ? ControlRequirement.Browser : 0) | (current.Network ? ControlRequirement.Network : 0)
            | (current.RunCommands ? ControlRequirement.RunCommands : 0));
        throw new UnauthorizedAccessException("Turned off in T-Rex Permissions: " + ControlPermissions.Describe(missing) + ". Full Access does not override it. Ask the user to change the setting.");
    }

    /// <summary>
    /// Bridge tools that only show, read or request (the install pipeline decides installs). They still pass the bridge's own
    /// permission checks. Navigation and terminal commands are not in this list: the tool gateway asks about each exact call.
    /// </summary>
    public static readonly IReadOnlySet<string> ReadOnlyTools = new HashSet<string>(StringComparer.Ordinal)
        { "panel_open", "panel_close", "browser_read", "browser_close", "file_open", "ability_find", "skill_load", "computer_info", "tools_list", "tool_status", "tool_install", "install_request", "skills_list", "chat_read", "thread_start", "thread_list", "thread_result", "thread_send", "thread_peek", "connection_status", "connection_retry" };

    public IReadOnlyList<string> ToolNames => _tools.Select(tool => tool.Name).ToList();

    private static McpServerSpec RelaySpec(IReadOnlyDictionary<string, string> environment)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("T-Rex executable could not be resolved.");
        var args = new List<string>();
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Add(Assembly.GetEntryAssembly()?.Location ?? throw new InvalidOperationException("T-Rex entry assembly could not be resolved."));
        args.Add(RelayFlag);
        // Every tool checks the user's switches on each call (Demand), so the agent's own prompt adds nothing.
        return new(ServerName, executable, args, environment) { ToolsPreApproved = true };
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                Runtime.Background.FireAndLog(() => ServeAsync(connected), "control_bridge_serve");
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { if (_stop.IsCancellationRequested) break; }
            finally { if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false); }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var input = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var output = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
                // The pipe is limited to the current user, but any of the user's processes could connect. Only a relay started with this
                // bridge's token is served; anything else is disconnected before a single tool is listed.
                var (authenticated, context, openOnly) = await AuthenticateAsync(input).ConfigureAwait(false);
                if (!authenticated)
                {
                    Audited?.Invoke("connection", "refused: missing or wrong control token", false);
                    return;
                }
                Connected?.Invoke();
                await MemoryMcpServer.RunAsync(input, output, ServerName, Offered(openOnly).Select(tool => tool.Definition),
                    (name, arguments, token) => CallOfferedAsync(name, arguments, context, openOnly, token), null, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>The window's token serves the window (no context); a request's token serves that request's context. Anything else is refused.</summary>
    private async Task<(bool Ok, ControlContext? Context, bool OpenOnly)> AuthenticateAsync(StreamReader input)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        string? line;
        try { line = await input.ReadLineAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return (false, null, false); }
        return Authorize(line);
    }

    /// <summary>The window's token serves the window (no context); a request's token serves that request's context. Anything else is refused.</summary>
    private (bool Ok, ControlContext? Context, bool OpenOnly) Authorize(string? line)
    {
        if (line is null || line.Length != _token.Length) return (false, null, false);
        var presented = Encoding.ASCII.GetBytes(line);
        static bool Same(byte[] presented, string token) => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(presented, Encoding.ASCII.GetBytes(token));
        if (Same(presented, _token)) return (true, null, false);
        lock (_leases)
            foreach (var (token, lease) in _leases)
                if (Same(presented, token)) return (true, lease.Context, lease.OpenOnly);
        return (false, null, false);
    }

    private IEnumerable<ControlTool> Offered(bool openOnly) => openOnly ? _tools.Where(tool => ReadOnlyTools.Contains(tool.Name)) : _tools;

    /// <summary>A call from outside the app: a token limited to the open tools runs nothing else, whatever name it sends.</summary>
    private Task<object?> CallOfferedAsync(string name, JsonElement arguments, ControlContext? context, bool openOnly, CancellationToken token) =>
        openOnly && !ReadOnlyTools.Contains(name) ? throw new ArgumentException("Unknown T-Rex control tool: " + name) : CallAsync(name, arguments, context, token);

    /// <summary>Runs one tool the way an agent's call would. Public so tests and the app can use the same path.</summary>
    public Task<object?> CallAsync(string name, JsonElement arguments, CancellationToken token) => CallAsync(name, arguments, null, token);

    /// <summary>Runs one tool for the request <paramref name="context"/> stands for (null: the window). Handlers read it as <see cref="CallContext"/>.</summary>
    public async Task<object?> CallAsync(string name, JsonElement arguments, ControlContext? context, CancellationToken token)
    {
        var tool = _tools.FirstOrDefault(item => item.Name == name) ?? throw new ArgumentException("Unknown T-Rex control tool: " + name);
        var summary = Summarize(arguments);
        Current.Value = context;
        try
        {
            // Dispatch boundary: the user's switches are read now, not when the tool was listed or the request started.
            Demand(tool.Requires, context);
            var result = await tool.Handler(arguments, token).ConfigureAwait(false);
            Audited?.Invoke(name, summary, true);
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or InvalidOperationException or IOException or JsonException or KeyNotFoundException)
        {
            Audited?.Invoke(name, summary + " · " + ex.Message, false);
            throw;
        }
    }

    private static string Summarize(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object) return "";
        var parts = arguments.EnumerateObject().Select(property => property.Name + "=" + (property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString())).Take(4);
        var text = string.Join(", ", parts);
        return Runtime.Redactor.Redact(text.Length > 160 ? text[..157] + "..." : text);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        StopHttp();
        try { await _accept.ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        _stop.Dispose();
        // The bridge is gone, so its configuration files would only name a pipe that no longer exists.
        ControlBridgeConfig.Forget();
    }

    /// <summary>The token kept in the file <paramref name="path"/> names: an absolute path to a small file, else null.</summary>
    internal static string? TokenFromFile(string? path)
    {
        try
        {
            if (path is not { Length: > 0 } || !Path.IsPathFullyQualified(path) || !File.Exists(path) || new FileInfo(path).Length > 256) return null;
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>
    /// The process started by an agent: forwards standard input and output to the app's pipe. The pipe and the token come from its
    /// environment, or, for an agent that doesn't pass a server its environment, from "--pipe NAME --token-file PATH" after the flag (the
    /// token itself never goes on a command line). Each start is written to a short log (never the token), so a relay that an agent
    /// starts and that stops at once says why.
    /// </summary>
    public static async Task<int> RelayAsync(string[] args)
    {
        RelayLog("started with " + args.Length + " arguments" + ((Environment.GetEnvironmentVariable("TEMP") ?? Environment.GetEnvironmentVariable("TMPDIR")) is null ? ", no TEMP in its environment" : ""));
        var name = Environment.GetEnvironmentVariable(PipeVariable);
        var tokenFile = Environment.GetEnvironmentVariable(TokenFileVariable);
        if (args.Length == 5 && args[0] == RelayFlag && args[1] == "--pipe" && args[3] == "--token-file")
        {
            name ??= args[2];
            tokenFile ??= args[4];
        }
        else if (args is not [RelayFlag]) { RelayLog("refused: unexpected arguments (" + args.Length + ")"); return 2; }
        var token = Environment.GetEnvironmentVariable(TokenVariable) ?? TokenFromFile(tokenFile);
        if (name is null || !name.StartsWith(PipePrefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[PipePrefix.Length..], "N", out _))
        { RelayLog("refused: no pipe name" + (name is null ? " (not in its environment or arguments)" : " (malformed)")); return 2; }
        if (token is not { Length: 64 })
        { RelayLog("refused: no token (" + (tokenFile is null ? "none in its environment or arguments" : "token file unreadable: " + tokenFile) + ")"); return 2; }
        // An entry left in some agent's settings by an app that has since closed names a pipe nobody serves: it says so at once instead
        // of waiting ten seconds for it (the agent then just doesn't have these tools).
        if (!PipeExists(name)) { RelayLog("refused: " + name + " isn't served by any running app (an old entry)"); return 1; }
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var stop = new CancellationTokenSource();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await pipe.ConnectAsync(10000, stop.Token).ConfigureAwait(false);
            await pipe.WriteAsync(Encoding.ASCII.GetBytes(token + "\n"), stop.Token).ConfigureAwait(false);
            RelayLog("connected to " + name + " in " + clock.ElapsedMilliseconds + " ms");
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            long sent = 0, received = 0;
            var upload = CopyCountingAsync(input, pipe, bytes => sent += bytes, stop.Token);
            var download = CopyCountingAsync(pipe, output, bytes => received += bytes, stop.Token);
            var first = await Task.WhenAny(upload, download).ConfigureAwait(false);
            RelayLog((first == upload ? "the agent closed its side" : "the app closed its side") + " after " + clock.ElapsedMilliseconds + " ms ("
                + sent + " bytes from the agent, " + received + " bytes to it)"
                + (first.Exception is { } failed ? ": " + failed.GetBaseException().Message : ""));
            await first.ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            RelayLog("failed after " + clock.ElapsedMilliseconds + " ms: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    /// <summary>Whether a pipe of that name is being served right now (unknown counts as yes).</summary>
    private static bool PipeExists(string name)
    {
        try
        {
            // On Windows pipes are listed under \\.\pipe\. Elsewhere .NET puts them in the temporary folder, which an agent may set
            // differently for the relay, so there it is simply tried.
            // The list is read, the pipe is not touched: File.Exists opens it, which the bridge counts as a caller without a token.
            return !OperatingSystem.IsWindows() || Directory.EnumerateFiles(@"\\.\pipe\").Any(pipe => pipe.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    private static async Task CopyCountingAsync(Stream from, Stream to, Action<int> counted, CancellationToken token)
    {
        var buffer = new byte[16384];
        int read;
        while ((read = await from.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            await to.FlushAsync(token).ConfigureAwait(false);
            counted(read);
        }
    }

    /// <summary>Where relays write what happened to them (a few lines each, no secrets).</summary>
    /// The user's local app-data folder comes from the system itself, not the environment, so the log is written even when an agent starts
    /// the relay with almost no environment (no TEMP).
    public static string RelayLogPath
    {
        get
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.IsPathRooted(local) ? Path.Combine(local, "Trex", "trex-control-relay.log") : Path.Combine(Path.GetTempPath(), "trex-control-relay.log");
        }
    }

    private static void RelayLog(string line)
    {
        try
        {
            var path = RelayLogPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
            File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + " pid " + Environment.ProcessId + " parent-env-pipe="
                + (Environment.GetEnvironmentVariable(PipeVariable) is null ? "no" : "yes") + " " + line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
