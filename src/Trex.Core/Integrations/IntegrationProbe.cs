using System.Text.Json;
using Trex.Core.Platform;

namespace Trex.Core.Integrations;

/// <summary>
/// Real presence checks for library projects: a command T-Rex or the user installed, a Python module the T-Rex Python environment (then the system python)
/// can import, or skills registered from the project's repository. This is the single answer used by Install, Re-check, the Tools list and the Team view.
/// </summary>
public static class IntegrationProbe
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string? Result)> Modules = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised when a background check finds a different answer than before, so a visible list can refresh itself.</summary>
    public static event Action? Changed;

    /// <summary>Blocking check. Use it off the UI thread, or in tests.</summary>
    public static string? Detect(IPlatformService platform, IntegrationEntry entry)
    {
        if (entry.Executable.Length > 0 && platform.FindExecutable(entry.Executable) is { } found) return found;
        if (entry.SkillFolders.Count > 0 && SkillsRegistered(platform, entry)) return "Skills registered from " + entry.Repository;
        if (entry.IsMcpServer && McpConfigured(platform, entry) is { } configured) return configured;
        return entry.PythonModule.Length > 0 ? PythonModule(platform, entry.PythonModule) : null;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string? Result)> McpAnswers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where an MCP server is already configured: first T-Rex's own MCP list, then the settings of the agents and editors on this computer
    /// (OpenCode, Claude Code, Antigravity, Codex, Gemini CLI, Cursor, VS Code and others). Reads files only; never changes them. Cached for a few seconds.
    /// </summary>
    public static string? McpConfigured(IPlatformService platform, IntegrationEntry entry)
    {
        if (McpAnswers.TryGetValue(entry.Id, out var cached) && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromSeconds(4)) return cached.Result;
        string? result = null;
        try
        {
            if (InTrexMcpList(platform, entry)) result = "Linked in T-Rex's connected tools";
            else if (MentionedIn(new Trex.Core.Connections.McpConfigScanner(platform).Scan(null), entry) is { } server)
                result = $"Configured in {server.Source} ({Path.GetFileName(server.ConfigPath)})";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        McpAnswers[entry.Id] = (DateTimeOffset.UtcNow, result);
        return result;
    }

    /// <summary>The configured server that matches the entry by name, command, arguments or address, or null.</summary>
    internal static Trex.Core.Connections.ExternalMcpServer? MentionedIn(IEnumerable<Trex.Core.Connections.ExternalMcpServer> servers, IntegrationEntry entry) =>
        servers.FirstOrDefault(server => entry.McpMatch.Any(term => new[] { server.Name, server.Command, server.Url, string.Join(' ', server.Args) }
            .Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase))));

    private static bool InTrexMcpList(IPlatformService platform, IntegrationEntry entry)
    {
        var registry = Path.Combine(platform.Paths.Skills, "installed.json");
        if (!File.Exists(registry)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(registry));
        if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
        foreach (var skill in document.RootElement.EnumerateArray())
        {
            if (!Property(skill, "manifest", out var manifest) || !Property(manifest, "mcp", out var mcp) || mcp.ValueKind != JsonValueKind.Object) continue;
            var text = new List<string>();
            if (Property(manifest, "name", out var name) && name.GetString() is { } label) text.Add(label);
            if (Property(mcp, "command", out var command) && command.GetString() is { } program) text.Add(program);
            if (Property(mcp, "url", out var url) && url.GetString() is { } address) text.Add(address);
            if (Property(mcp, "args", out var args) && args.ValueKind == JsonValueKind.Array) text.AddRange(args.EnumerateArray().Select(item => item.GetString() ?? ""));
            if (entry.McpMatch.Any(term => text.Any(item => item.Contains(term, StringComparison.OrdinalIgnoreCase)))) return true;
        }
        return false;
    }

    /// <summary>
    /// Never blocks. A command is looked up at once. A Python module answer comes from the cache; when there is none, or it is older than a minute,
    /// a background check starts and <see cref="Changed"/> fires if the answer is different. Lists therefore open instantly and correct themselves.
    /// </summary>
    public static string? Peek(IPlatformService platform, IntegrationEntry entry)
    {
        if (entry.Executable.Length > 0 && platform.FindExecutable(entry.Executable) is { } found) return found;
        if (entry.SkillFolders.Count > 0 && SkillsRegistered(platform, entry)) return "Skills registered from " + entry.Repository;
        if (entry.IsMcpServer && McpConfigured(platform, entry) is { } configured) return configured;
        if (entry.PythonModule.Length == 0) return null;
        var module = entry.PythonModule;
        var known = Modules.TryGetValue(module, out var cached);
        if (!known || DateTimeOffset.UtcNow - cached.At > TimeSpan.FromMinutes(1))
        {
            if (Running.TryAdd(module, true))
                Runtime.Background.FireAndLog(() =>
                {
                    try
                    {
                        var before = Modules.TryGetValue(module, out var old) ? old.Result : null;
                        var after = Probe(platform, module);
                        if (!string.Equals(before, after, StringComparison.Ordinal)) Changed?.Invoke();
                    }
                    finally { Running.TryRemove(module, out _); }
                }, "integration_probe_" + module);
        }
        return known ? cached.Result : null;
    }

    /// <summary>Forget what was learned, for example right after an installation ends.</summary>
    public static void Invalidate() { Modules.Clear(); McpAnswers.Clear(); }

    /// <summary>Asks python (isolated mode) whether the module can be imported. Cached for a minute.</summary>
    public static string? PythonModule(IPlatformService platform, string module)
    {
        if (Modules.TryGetValue(module, out var cached) && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(1)) return cached.Result;
        return Probe(platform, module);
    }

    /// <summary>True when the entry's skills are registered with T-Rex (read from the skills registry file).</summary>
    public static bool SkillsRegistered(IPlatformService platform, IntegrationEntry entry)
    {
        var registry = Path.Combine(platform.Paths.Skills, "installed.json");
        if (!File.Exists(registry)) return false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(registry));
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var skill in document.RootElement.EnumerateArray())
            {
                if (!Property(skill, "manifest", out var manifest) || !Property(manifest, "source", out var source)) continue;
                if (Property(source, "repository", out var repository) && string.Equals(repository.GetString(), entry.Repository, StringComparison.OrdinalIgnoreCase)
                    && Property(source, "basePath", out var basePath) && basePath.GetString() is { } path) present.Add(path.Trim('/'));
            }
            // At least one folder of the repository is registered. A folder without a valid SKILL.md is never a skill and never counts as missing.
            return entry.SkillFolders.Any(folder => present.Contains(folder.Trim('/')));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Property(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in element.EnumerateObject())
            if (property.Name.Replace("_", "").Equals(name.Replace("_", ""), StringComparison.OrdinalIgnoreCase)) { value = property.Value; return true; }
        return false;
    }

    /// <summary>The real reason a project is not found, for a failed install: which program was looked for where, or what Python said.</summary>
    public static string Diagnose(IPlatformService platform, IntegrationEntry entry)
    {
        var parts = new List<string>();
        if (entry.Executable.Length > 0)
            parts.Add($"The command \"{entry.Executable}\" was not found in: " + string.Join("; ", ManagedRuntimes.BinDirectories(platform.Paths.DataRoot).Concat(platform.SearchPath.Take(6))) + ".");
        if (entry.PythonModule.Length > 0)
        {
            var candidates = ManagedRuntimes.PythonCandidates(platform);
            if (candidates.Count == 0) parts.Add("No Python was found to import \"" + entry.PythonModule + "\".");
            foreach (var (path, source) in candidates)
                parts.Add($"{source} ({path}): " + ImportError(path, entry.PythonModule));
        }
        if (entry.IsMcpServer) parts.Add("No connected tool matching " + string.Join(" / ", entry.McpMatch) + " is configured in T-Rex or in a connected agent.");
        if (entry.SkillFolders.Count > 0) parts.Add("Not every skill folder of " + entry.Repository + " is registered in T-Rex yet.");
        return string.Join(" ", parts);
    }

    private static string ImportError(string python, string module)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python)
            {
                ArgumentList = { "-I", "-c", "import importlib,sys\ntry:\n    importlib.import_module(sys.argv[1]); print('ok')\nexcept Exception as e:\n    print(type(e).__name__ + ': ' + str(e))", module },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (process is null) return "could not start";
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(8000)) { process.Kill(true); return "timed out"; }
            return output.Result.Trim();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "could not start"; }
    }

    private static string? Probe(IPlatformService platform, string module)
    {
        string? result = null;
        // T-Rex's own Python environment first (where Install puts things), then the system python the user may have used by hand.
        foreach (var (python, source) in ManagedRuntimes.PythonCandidates(platform))
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python)
                {
                    ArgumentList = { "-I", "-c", "import importlib.util,sys;sys.exit(0 if importlib.util.find_spec(sys.argv[1]) else 1)", module },
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                });
                if (process is not null && process.WaitForExit(6000) && process.ExitCode == 0) { result = "Python module " + module + " (" + source + ")"; break; }
                if (process is { HasExited: false }) process.Kill(true);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        Modules[module] = (DateTimeOffset.UtcNow, result);
        return result;
    }
}
