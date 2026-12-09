using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Core.Connections;

public enum GraphifyIndexState { Missing, Invalid, Ready, TooLarge }

public sealed class GraphifyExtension(ManagedPackages packages, IPlatformService platform, ProcessRunner runner)
{
    /// <summary>
    /// The Graphify tools T-Rex treats as reads. Graphify is a third-party program, so the list names each reviewed tool rather than trusting the
    /// package wholesale: these are the ten tools graphifyy 0.9.106 serves (graphify/serve.py in the published wheel), and every handler only reads
    /// the local graph or the repository's git head. A name here is the only one that skips the approval question, so a tool a later version adds
    /// stays unapproved until it is reviewed.
    /// </summary>
    public static readonly IReadOnlySet<string> ReadOnlyTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "query_graph", "get_node", "get_neighbors", "get_community", "god_nodes",
        "graph_stats", "shortest_path", "list_prs", "get_pr_impact", "triage_prs",
    };

    public const string Id = "graphify-local";
    /// <summary>
    /// What Graphify asks to have installed: the [mcp] extra and the second console script it adds are this entry's own data, so the installer reads a
    /// spec and a required program instead of naming a package.
    /// </summary>
    public static PackageRef Package => new("pypi", "graphifyy", Version, "graphify", [])
    {
        InstallSpec = $"graphifyy[mcp]=={Version}",
        RequiredScripts = ["graphify-mcp"],
    };
    public const string Version = "0.9.106";
    private readonly SemaphoreSlim _operation = new(1);
    private readonly object _graphGate = new();
    private (string Path, DateTime Stamp, long Bytes, GraphifyGraph Graph)? _cachedGraph;
    public ManagedInstall? Installed => packages.Installed(Id);
    public bool HasInstallRecord => packages.HasInstallRecord(Id);
    public bool HasUv => platform.FindExecutable("uv") is not null;

    public async Task InstallAsync(CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try { await packages.InstallAsync(Id, Package, null, token, "Graphify").ConfigureAwait(false); }
        finally { _operation.Release(); }
    }

    public async Task UninstallAsync(CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!packages.Remove(Id)) throw new IOException("Graphify could not be removed. Close active Graphify sessions and retry.");
        }
        finally { _operation.Release(); }
    }

    public string GraphFile(string project)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        return Path.Combine(platform.Paths.DataRoot, "code-graphs", key, "graph.json");
    }

    public async Task IndexAsync(string project, CancellationToken token)
    {
        var root = new DirectoryInfo(Path.GetFullPath(project));
        if (!root.Exists) throw new DirectoryNotFoundException("The project folder is unavailable.");
        for (var directory = root; directory is not null; directory = directory.Parent)
            if (directory.LinkTarget is not null || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Graphify requires the actual project folder. Linked paths are not indexed.");
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var install = Verified();
            var graph = GraphFile(project);
            var rebuild = IndexState(project) == GraphifyIndexState.Invalid;
            if (rebuild)
            {
                Memory.MemorySelectedFiles.DemandRegular(graph);
                File.Move(graph, graph + ".invalid-" + Guid.NewGuid().ToString("N"));
            }
            await RunCoreAsync(install, project, rebuild ? ["update", root.FullName, "--no-cluster", "--force"]
                : ["update", root.FullName, "--no-cluster"], token).ConfigureAwait(false);
            if (IndexState(project) is not (GraphifyIndexState.Ready or GraphifyIndexState.TooLarge))
                throw new IOException("Graphify did not produce a readable code index. Check that the project has supported source files.");
        }
        finally { _operation.Release(); }
    }

    public GraphifyIndexState IndexState(string project)
    {
        var file = new FileInfo(GraphFile(project));
        if (!file.Exists) return GraphifyIndexState.Missing;
        try
        {
            Memory.MemorySelectedFiles.DemandRegular(file.FullName);
            if (file.Length > GraphifyGraph.MaxPreviewBytes) return GraphifyIndexState.TooLarge;
            OpenGraph(project);
            return GraphifyIndexState.Ready;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return GraphifyIndexState.Invalid;
        }
    }

    public GraphifyGraph OpenGraph(string project)
    {
        var file = new FileInfo(GraphFile(project));
        lock (_graphGate)
        {
            if (_cachedGraph is { } cached && cached.Path == file.FullName && cached.Stamp == file.LastWriteTimeUtc && cached.Bytes == file.Length)
                return cached.Graph;
            var graph = GraphifyGraph.Read(file.FullName);
            _cachedGraph = (file.FullName, file.LastWriteTimeUtc, file.Length, graph);
            return graph;
        }
    }

    public IReadOnlyList<GraphifySymbol> FindCode(string project, string query, int limit = 6)
    {
        if (Installed is null || !File.Exists(GraphFile(project)) || string.IsNullOrWhiteSpace(query)) return [];
        var stamp = File.GetLastWriteTimeUtc(GraphFile(project));
        return OpenGraph(project).CurrentSourceLeads(Path.GetFullPath(project), query, stamp, limit);
    }

    public Task<string> QueryAsync(string project, string query, CancellationToken token) =>
        RunAsync(project, ["query", query, "--graph", GraphFile(project), "--budget", "1600"], token);

    public McpServerSpec? ServerFor(ProjectProfile project)
    {
        // The MCP launcher is one of the files the package RECORD lists, so it is checked with the rest before an agent gets it.
        if (!project.GraphifyEnabled || !project.GraphifyAgentAccess || packages.VerifiedInstall(Id, out _) is not { } install) return null;
        var graph = GraphFile(project.Path);
        var command = Path.Combine(Path.GetDirectoryName(install.Command)!,
            OperatingSystem.IsWindows() ? "graphify-mcp.exe" : "graphify-mcp");
        return File.Exists(command) && IndexState(project.Path) == GraphifyIndexState.Ready ? new("Graphify", command, ["--graph", graph],
            new Dictionary<string, string>(), SkillId: Id) : null;
    }

    /// <summary>The install, refused when its program or package files changed after T-Rex installed it.</summary>
    private ManagedInstall Verified() => packages.VerifiedInstall(Id, out var problem)
        ?? throw new InvalidOperationException(problem is null ? "Install Graphify from Tools first." : $"Graphify was not run: {problem}. Reinstall it from Tools.");

    private async Task<string> RunAsync(string project, IReadOnlyList<string> args, CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var install = Verified();
            return await RunCoreAsync(install, project, args, token).ConfigureAwait(false);
        }
        finally { _operation.Release(); }
    }

    private async Task<string> RunCoreAsync(ManagedInstall install, string project, IReadOnlyList<string> args, CancellationToken token)
    {
        var output = Path.GetDirectoryName(GraphFile(project))!;
        Directory.CreateDirectory(output);
        Memory.MemorySelectedFiles.DemandRegular(output);
        var environment = packages.IsolatedToolEnvironment(Id);
        environment["GRAPHIFY_OUT"] = output;
        var result = await runner.RunAsync(new()
        {
            FileName = install.Command, Arguments = args, WorkingDirectory = output,
            Environment = environment,
            Timeout = TimeSpan.FromMinutes(8), MaxCaptureChars = 64 * 1024, HideCommandArguments = true, Label = "Graphify",
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result.Outcome != ProcessOutcome.Ok)
            throw new IOException($"Graphify {result.Outcome}: {Redactor.Redact(result.Stderr.Length > 0 ? result.Stderr : result.ErrorMessage)}");
        return result.Stdout;
    }
}
