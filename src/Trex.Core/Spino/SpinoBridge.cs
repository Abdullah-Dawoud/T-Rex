using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;
using Trex.Core.Connections;

namespace Trex.Core.Spino;

/// <summary>
/// Spino's computer-control tools as an MCP server any agent can be started with (OpenCode, Codex, Claude Code, Gemini…), so every
/// model Spino uses calls the same tools natively, in its own loop. Agents see an ordinary stdio server (the app started with the relay
/// flag); every call comes back here, into Spino's one running set of tools, where the app sees it (its pointer, what it is doing, a
/// drafted message waiting for the person's yes). Only the tools a model may use are served: nothing that deletes or sends.
/// </summary>
public sealed class SpinoBridge
{
    public const string ServerName = "spino";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static SpinoBridge? _shared;

    private readonly TrexControlBridge _bridge;
    private volatile ISpinoTools? _tools;

    /// <summary>Called when a tool is about to run and when it has run, for whichever request is running now.</summary>
    public Action<string, JsonElement>? ToolStarting { get; set; }
    public Action<SpinoToolRun>? ToolFinished { get; set; }

    /// <summary>What the person says while the request runs reaches the agent with its next step's result.</summary>
    public SpinoSteering? Steering { get; set; }

    /// <summary>Called when the tools say they are at work inside a call (a step done, a line a command prints): whoever waits for the answer goes on waiting.</summary>
    public Action? Working { get; set; }

    /// <summary>True once the person stopped the request: an agent that hasn't noticed yet does nothing more with their computer.</summary>
    public bool Halted { get; set; }

    /// <summary>The request was given up: the step that is running ends now, and no other begins for it.</summary>
    internal void GiveUp()
    {
        Halted = true;
        _tools?.Stop();
    }

    /// <summary>The server definition an agent is started with: the app itself, started with the relay flag (a stdio server).</summary>
    public McpServerSpec Spec { get; }

    /// <summary>
    /// The same tools served by the app itself over HTTP on this computer (null if no local port could be opened). Agents that take an HTTP
    /// server (Codex, Claude Code, OpenCode) get this one: they start no program for it, so nothing depends on the environment they pass or
    /// on how they start a command.
    /// </summary>
    public McpServerSpec? HttpSpec { get; }

    /// <summary>Test seam: false gives every agent the stdio definition.</summary>
    internal static bool PreferHttp { get; set; } = true;

    /// <summary>The bridge made for this app, once there is one.</summary>
    public static SpinoBridge? Shared => _shared;

    /// <summary>Spino's tools for an agent that takes an HTTP server (OpenCode's own server among them).</summary>
    public McpServerSpec HttpOrRelay => PreferHttp && HttpSpec is { } http ? http : Spec;

    /// <summary>Spino's tools as <paramref name="adapter"/> is best started with them.</summary>
    public McpServerSpec SpecFor(IAgentAdapter adapter) =>
        PreferHttp && HttpSpec is { } http && adapter is CodexAdapter or ClaudeCodeAdapter or OpenCodeAdapter ? http : Spec;

    private int _connections;

    /// <summary>How many times an agent has connected to Spino's tools: none during a request means that agent never had them.</summary>
    public int Connections => Volatile.Read(ref _connections);

    /// <summary>The tools served, by name.</summary>
    public IReadOnlyList<string> Tools { get; }

    private SpinoBridge(IReadOnlyList<McpToolDescription> described, ISpinoTools tools, Func<McpServerSpec, McpServerSpec>? relay)
    {
        _tools = tools;
        var offered = described.Where(tool => SpinoModel.Offered.Contains(tool.Name) && !tool.DeclaresDestructive).ToList();
        Tools = offered.Select(tool => tool.Name).ToList();
        _bridge = new TrexControlBridge(offered.Select(Tool), () => new ControlPermissions(true, true, true));
        _bridge.Connected += () => Interlocked.Increment(ref _connections);
        var spec = _bridge.Spec with { Name = ServerName };
        spec = relay is null ? spec : relay(spec);
        Spec = WithArguments(spec);
        HttpSpec = _bridge.HttpSpec(_bridge.Spec) is { } http ? http with { Name = ServerName } : null;
    }

    /// <summary>
    /// The one bridge for this app, made on first use with the tools' own descriptions. Later calls point it at the tools that are running
    /// now (they are restarted when Spino is turned off and on). <paramref name="relay"/> is a test seam for the relay command.
    /// </summary>
    public static async Task<SpinoBridge> ForAsync(ISpinoTools tools, CancellationToken cancellationToken, Func<McpServerSpec, McpServerSpec>? relay = null)
    {
        if (_shared is { } ready) { ready._tools = tools; return ready; }
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_shared is { } made) { made._tools = tools; return made; }
            var described = await tools.ListToolsAsync(cancellationToken).ConfigureAwait(false);
            return _shared = new SpinoBridge(described, tools, relay);
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// The pipe and a token file also go to the relay as arguments: some agents (OpenCode 2 among them) start a server without the
    /// environment they were given for it, and the relay then had nothing to connect with and closed at once. The token itself stays off
    /// the command line, in a file only this user can read.
    /// </summary>
    private static McpServerSpec WithArguments(McpServerSpec spec)
    {
        if (spec.Arguments.Count == 0 || spec.Arguments[^1] != TrexControlBridge.RelayFlag
            || !spec.SecretEnvironment.TryGetValue("TREX_CONTROL_PIPE", out var pipe)
            || !spec.SecretEnvironment.TryGetValue(TrexControlBridge.TokenVariable, out var token)) return spec;
        try
        {
            // An absolute folder: the agent starts the relay in a folder of its own, where a relative path would point nowhere.
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathRooted(local)) local = Path.GetTempPath();
            var folder = Path.GetFullPath(Path.Combine(local, "Trex", "spino-control"));
            Directory.CreateDirectory(folder);
            Platform.SecureFile.RestrictDirectory(folder);
            foreach (var old in Directory.GetFiles(folder, "token-*"))
                try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old); } catch (IOException) { }
            var file = Path.Combine(folder, "token-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(file, token);
            Platform.SecureFile.RestrictFile(file);
            return spec with { Arguments = [.. spec.Arguments, "--pipe", pipe, "--token-file", file] };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return spec; }
    }

    /// <summary>Test seam: forget the shared bridge.</summary>
    internal static void ResetForTests() => _shared = null;

    /// <summary>Whose tools the agents reach now. A check works with tools of its own and gives these back afterwards.</summary>
    public static ISpinoTools? Serving
    {
        get => _shared?._tools;
        set { if (value is not null && _shared is { } bridge) bridge._tools = value; }
    }

    private ControlTool Tool(McpToolDescription tool)
    {
        JsonObject properties = [];
        string[] required = [];
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(tool.InputSchema) ? "{}" : tool.InputSchema) is JsonObject schema)
            {
                if (schema["properties"] is JsonObject listed) properties = (JsonObject)listed.DeepClone();
                if (schema["required"] is JsonArray names) required = names.Select(name => name?.GetValue<string>() ?? "").Where(name => name.Length > 0).ToArray();
            }
        }
        catch (JsonException) { }
        return new ControlTool(tool.Name, tool.Description, properties, required, (arguments, token) => CallAsync(tool.Name, arguments, token));
    }

    private async Task<object?> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (_tools is not { } tools) return new { ok = false, error = "Spino's tools aren't running right now." };
        // The arguments belong to the request's JSON, which is freed once the call has answered; the run keeps its own copy (it is read
        // again later, for the conversation's history and the app's view).
        arguments = arguments.Clone();
        if (Halted) return new { ok = false, stopped = true, error = "The person stopped this request. Do nothing more." };
        if (Steering?.Hold(arguments) is { } held) return held;
        var at = Environment.TickCount64;
        // Its end is told to the request it began in, also when that one was stopped meanwhile: never to the next.
        var finished = ToolFinished;
        ToolStarting?.Invoke(name, arguments);
        JsonElement result;
        try { result = await tools.CallAsync(name, arguments, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException)
        { result = JsonSerializer.SerializeToElement(new { ok = false, error = "Spino's tools didn't answer: " + ex.Message }); }
        finished?.Invoke(new SpinoToolRun(name, arguments, SpinoPicture.Without(result), at));
        return Steering?.With(result) ?? result;
    }
}
