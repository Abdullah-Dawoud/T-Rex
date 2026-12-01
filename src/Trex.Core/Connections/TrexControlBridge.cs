using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

/// <summary>One tool an agent can call to control T-Rex itself (the side panel, its browser, terminal, file viewer and installers).</summary>
public sealed record ControlTool(string Name, string Description, object Properties, string[] Required, Func<JsonElement, CancellationToken, Task<object?>> Handler)
{
    internal object Definition => new { name = Name, description = Description, inputSchema = new { type = "object", properties = Properties, required = Required, additionalProperties = false } };
}

/// <summary>
/// The built-in "trex_control" MCP server. Agents see an ordinary stdio server (T-Rex starts itself with <see cref="RelayFlag"/>); the relay forwards to a
/// named pipe that only this Windows user can open, served by the running T-Rex app. Every tool runs inside T-Rex, where the user can watch it.
/// </summary>
public sealed class TrexControlBridge : IAsyncDisposable
{
    public const string RelayFlag = "--trex-control-relay";
    public const string ServerName = "trex_control";
    private const string PipeVariable = "TREX_CONTROL_PIPE";
    private const string PipePrefix = "tc-";
    private readonly string _pipeName = PipePrefix + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private readonly IReadOnlyList<ControlTool> _tools;
    private readonly Task _accept;
    private int _disposed;

    /// <summary>Raised for every call (tool name, short summary, whether it worked) so the Activity view can show what an agent did.</summary>
    public event Action<string, string, bool>? Audited;

    public TrexControlBridge(IEnumerable<ControlTool> tools)
    {
        _tools = tools.ToList();
        Spec = RelaySpec(new Dictionary<string, string> { [PipeVariable] = _pipeName });
        _accept = AcceptAsync();
    }

    /// <summary>The server definition every provider receives.</summary>
    public McpServerSpec Spec { get; }

    /// <summary>Every tool the app offers. Providers that need an explicit allow rule per tool (Antigravity: "mcp(server/tool)") are given exactly these and nothing broader.</summary>
    public static readonly string[] KnownTools =
    [
        "panel_open", "panel_close", "browser_open", "browser_search", "browser_read", "browser_close", "file_open", "terminal_run",
        "tools_list", "tool_status", "tool_install", "install_request", "skills_list", "skill_enable",
    ];

    public IReadOnlyList<string> ToolNames => _tools.Select(tool => tool.Name).ToList();

    private static McpServerSpec RelaySpec(IReadOnlyDictionary<string, string> environment)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("T-Rex executable could not be resolved.");
        var args = new List<string>();
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Add(Assembly.GetEntryAssembly()?.Location ?? throw new InvalidOperationException("T-Rex entry assembly could not be resolved."));
        args.Add(RelayFlag);
        return new(ServerName, executable, args, environment);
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
                await MemoryMcpServer.RunAsync(input, output, ServerName, _tools.Select(tool => tool.Definition), CallAsync, null, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    /// <summary>Runs one tool the way an agent's call would. Public so tests and the app can use the same path.</summary>
    public async Task<object?> CallAsync(string name, JsonElement arguments, CancellationToken token)
    {
        var tool = _tools.FirstOrDefault(item => item.Name == name) ?? throw new ArgumentException("Unknown T-Rex control tool: " + name);
        var summary = Summarize(arguments);
        try
        {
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
        try { await _accept.ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        _stop.Dispose();
    }

    /// <summary>The process started by an agent: forwards standard input and output to the app's pipe.</summary>
    public static async Task<int> RelayAsync(string[] args)
    {
        var name = Environment.GetEnvironmentVariable(PipeVariable);
        if (args is not [RelayFlag] || name is null || !name.StartsWith(PipePrefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name[PipePrefix.Length..], "N", out _)) return 2;
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var stop = new CancellationTokenSource();
        try
        {
            await pipe.ConnectAsync(10000, stop.Token).ConfigureAwait(false);
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var upload = input.CopyToAsync(pipe, stop.Token);
            var download = pipe.CopyToAsync(output, stop.Token);
            await (await Task.WhenAny(upload, download).ConfigureAwait(false)).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException) { return 1; }
    }
}
