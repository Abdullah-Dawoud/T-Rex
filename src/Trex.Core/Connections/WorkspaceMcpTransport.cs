using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

public enum AntigravityWorkspaceBinding { Ready, Missing, StaleRelay, Conflicting }

/// <summary>The provider sees a standard stdio server. Only the owning T-Rex request can perform operations.</summary>
public sealed class WorkspaceMcpTransport : IAsyncDisposable
{
    public const string RelayFlag = "--workspace-mcp-relay";
    internal const string ServerName = "trex_workspace";
    private const string PipeVariable = "TREX_WORKSPACE_MCP_PIPE";
    internal const string AntigravityAgent = "trex-workspace";
    internal const string AntigravityDefinition = """
        ---
        name: trex-workspace
        description: T-Rex workspace tools
        mainAgent: true
        subagent: false
        commandExecutionPolicy: off
        inheritMcp: true
        tools:
          - view_file
        ---
        Use the T-Rex workspace MCP server for workspace operations.
        """;
    private readonly CancellationTokenSource _stop;
    private readonly NamedPipeServerStream _pipe;
    private readonly Task _serve;
    private int _disposed;
    internal McpServerSpec Spec { get; }

    internal WorkspaceMcpTransport(IEnumerable<object> tools, Func<string, JsonElement, CancellationToken, Task<object?>> call, CancellationToken token)
    {
        var pipe = "trex-workspace-" + Guid.NewGuid().ToString("N");
        Spec = RelaySpec(new Dictionary<string, string> { [PipeVariable] = pipe });
        _pipe = new(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _serve = ServeAsync(tools, call);
    }

    private static McpServerSpec RelaySpec(IReadOnlyDictionary<string, string> environment)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("T-Rex executable could not be resolved.");
        var args = new List<string>();
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Add(Assembly.GetEntryAssembly()?.Location ?? throw new InvalidOperationException("T-Rex entry assembly could not be resolved."));
        args.Add(RelayFlag);
        return new(ServerName, executable, args, environment);
    }

    internal bool HasAntigravityBinding(string workspace) => InspectBinding(workspace, Spec) == AntigravityWorkspaceBinding.Ready;
    public static bool HasCurrentAntigravityBinding(string workspace) => CheckAntigravityBinding(workspace) == AntigravityWorkspaceBinding.Ready;
    public static AntigravityWorkspaceBinding CheckAntigravityBinding(string workspace) =>
        InspectBinding(workspace, RelaySpec(new Dictionary<string, string>()));

    private static AntigravityWorkspaceBinding InspectBinding(string workspace, McpServerSpec spec)
    {
        var agent = Path.Combine(workspace, ".agents", "agents", AntigravityAgent + ".md");
        var config = Path.Combine(workspace, ".agents", "mcp_config.json");
        try
        {
            DemandSafe(workspace);
            DemandSafe(Path.GetDirectoryName(config)!);
            DemandSafe(Path.GetDirectoryName(agent)!);
            DemandSafe(agent);
            DemandSafe(config);
            if (Directory.Exists(Path.Combine(Path.GetDirectoryName(agent)!, AntigravityAgent))
                || Directory.Exists(agent) || Directory.Exists(config)) return AntigravityWorkspaceBinding.Conflicting;
            var hasAgent = File.Exists(agent);
            if (hasAgent && (new FileInfo(agent).Length > 4096 || !MatchesAgent(File.ReadAllText(agent))))
                return AntigravityWorkspaceBinding.Conflicting;
            if (!File.Exists(config)) return AntigravityWorkspaceBinding.Missing;
            if (new FileInfo(config).Length > 32768) return AntigravityWorkspaceBinding.Conflicting;
            using var document = JsonDocument.Parse(File.ReadAllText(config));
            if (!document.RootElement.TryGetProperty("mcpServers", out var servers)) return AntigravityWorkspaceBinding.Missing;
            if (servers.ValueKind != JsonValueKind.Object) return AntigravityWorkspaceBinding.Conflicting;
            if (!servers.TryGetProperty(ServerName, out var server)) return AntigravityWorkspaceBinding.Missing;
            if (MatchesRelay(server, spec)) return hasAgent ? AntigravityWorkspaceBinding.Ready : AntigravityWorkspaceBinding.Missing;
            return hasAgent && IsPreviousPortableRelay(server, spec) ? AntigravityWorkspaceBinding.StaleRelay : AntigravityWorkspaceBinding.Conflicting;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException
            or KeyNotFoundException or InvalidOperationException or NotSupportedException) { return AntigravityWorkspaceBinding.Conflicting; }
    }

    private static bool MatchesAgent(string source) => source.Replace("\r\n", "\n").Trim() == AntigravityDefinition.Trim();

    private static bool MatchesRelay(JsonElement server, McpServerSpec spec)
    {
        return RelayCommand(server, spec) is { } command && File.Exists(spec.Command) && Sessions.SessionStore.SamePath(command, spec.Command);
    }

    private static string? RelayCommand(JsonElement server, McpServerSpec spec)
    {
        if (server.ValueKind != JsonValueKind.Object || !server.TryGetProperty("command", out var command)
            || command.ValueKind != JsonValueKind.String || command.GetString() is not { } path || !Path.IsPathFullyQualified(path)
            || !server.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Array
            || !server.EnumerateObject().All(property => property.Name is "command" or "args" or "timeoutSeconds")
            || !args.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() : null).SequenceEqual(spec.Arguments))
            return null;
        return path;
    }

    private static bool IsPreviousPortableRelay(JsonElement server, McpServerSpec spec) =>
        spec.Arguments.SequenceEqual([RelayFlag]) && RelayCommand(server, spec) is { } previous
        && !Sessions.SessionStore.SamePath(previous, spec.Command)
        && Path.GetFileName(previous).Equals("T-Rex.exe", StringComparison.OrdinalIgnoreCase)
        && server.TryGetProperty("timeoutSeconds", out var timeout) && timeout.ValueKind == JsonValueKind.Number
        && timeout.TryGetInt32(out var seconds) && seconds == 180;

    public static async Task ConfigureAntigravityAsync(string workspace, CancellationToken token, bool repairStaleRelay = false)
    {
        var spec = RelaySpec(new Dictionary<string, string>());
        var root = Path.GetFullPath(workspace);
        var gate = WorkspaceMcpFiles.Gate(root);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            MemorySelectedFiles.DemandRegular(root);
            var folder = Path.Combine(root, ".agents");
            var agents = Path.Combine(folder, "agents");
            var agent = Path.Combine(agents, AntigravityAgent + ".md");
            var config = Path.Combine(folder, "mcp_config.json");
            DemandSafe(folder);
            DemandSafe(agents);
            DemandSafe(agent);
            DemandSafe(config);
            var hasAgent = File.Exists(agent);
            if (hasAgent && (new FileInfo(agent).Length > 4096 ||
                !MatchesAgent(await File.ReadAllTextAsync(agent, token).ConfigureAwait(false))))
                throw new IOException("Workspace already defines a different trex-workspace agent. Existing configuration was preserved.");
            if (Directory.Exists(Path.Combine(agents, AntigravityAgent)))
                throw new IOException("A nested trex-workspace agent definition may conflict. Existing configuration was preserved.");

            var hasConfig = File.Exists(config);
            if (hasConfig && new FileInfo(config).Length > 32768) throw new IOException("Workspace MCP configuration exceeds the guided setup limit.");
            var original = hasConfig ? await File.ReadAllBytesAsync(config, token).ConfigureAwait(false) : [];
            var document = hasConfig ? JsonNode.Parse(original.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? original.AsSpan(3) : original) as JsonObject
                : new JsonObject();
            if (document is null || document["mcpServers"] is { } existing && existing is not JsonObject)
                throw new IOException("Workspace MCP configuration must contain an object of server entries.");
            var servers = document["mcpServers"] as JsonObject ?? new JsonObject();
            if (document["mcpServers"] is null) document["mcpServers"] = servers;
            var hasServer = servers.ContainsKey(ServerName);
            var savedServer = hasServer ? JsonSerializer.SerializeToElement(servers[ServerName]) : default;
            var repair = hasAgent && hasServer && repairStaleRelay && IsPreviousPortableRelay(savedServer, spec);
            if (hasServer && !repair && !MatchesRelay(savedServer, spec))
                throw new IOException("Workspace already defines a different trex_workspace server. Existing configuration was preserved.");
            if (hasAgent && hasServer && !repair) return;
            if (repair) servers[ServerName]!["command"] = spec.Command;
            if (!hasServer) servers[ServerName] = JsonSerializer.SerializeToNode(new { command = spec.Command, args = spec.Arguments, timeoutSeconds = 180 });
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(agents);
            DemandSafe(agents);
            if (!hasAgent)
                await WorkspaceMcpFiles.CreateAsync(agent, AntigravityDefinition + "\n", () => DemandSafe(agent), token).ConfigureAwait(false);
            if (!hasServer || repair)
            {
                try
                {
                    await WorkspaceMcpFiles.WriteConfigurationAsync(config, document.ToJsonString(new() { WriteIndented = true }) + "\n",
                        hasConfig ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)) : null,
                        () => DemandSafe(config), token).ConfigureAwait(false);
                }
                catch
                {
                    if (!hasAgent && File.Exists(agent) && File.ReadAllText(agent) == AntigravityDefinition + "\n") File.Delete(agent);
                    throw;
                }
            }
            if (InspectBinding(root, spec) != AntigravityWorkspaceBinding.Ready) throw new IOException("T-Rex could not verify the resulting workspace binding.");
        }
        finally { gate.Release(); }
    }

    private static void DemandSafe(string path)
    {
        if (new FileInfo(path).LinkTarget is not null) throw new UnauthorizedAccessException("Linked configuration paths are unavailable.");
        if (Directory.Exists(path) || File.Exists(path)) MemorySelectedFiles.DemandRegular(path);
    }

    private async Task ServeAsync(IEnumerable<object> tools, Func<string, JsonElement, CancellationToken, Task<object?>> call)
    {
        await _pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
        using var input = new StreamReader(_pipe, Encoding.UTF8, leaveOpen: true);
        using var output = new StreamWriter(_pipe, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        await MemoryMcpServer.RunAsync(input, output, ServerName, tools, call, null, _stop.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        await _pipe.DisposeAsync().ConfigureAwait(false);
        try { await _serve.ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
        _stop.Dispose();
    }

    public static async Task<int> RelayAsync(string[] args)
    {
        var name = Environment.GetEnvironmentVariable(PipeVariable);
        if (args is not [RelayFlag] || name is null || !name.StartsWith("trex-workspace-", StringComparison.Ordinal)
            || !Guid.TryParseExact(name["trex-workspace-".Length..], "N", out _)) return 2;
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
