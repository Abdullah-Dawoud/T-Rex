using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;

namespace Trex.Core.Connections;

/// <summary>
/// Gives agents that read their MCP servers from a configuration file the T-Rex control server. OpenCode is pointed at a file in T-Rex's own
/// data folder (OPENCODE_CONFIG), so nothing of T-Rex's is written into the person's project. Antigravity reads .agents/mcp_config.json from
/// the project itself and has no equivalent override, so its one entry is written there. Only the "trex_control" entry is ever written into a
/// project. Every other entry and setting is preserved, and a file T-Rex cannot read safely is left alone.
/// The bridge token never goes into a configuration file: it is written to a file under T-Rex's data folder (readable only by the user), and
/// the entry names that file in TREX_CONTROL_TOKEN_FILE, which the relay reads when the token variable is not set.
/// </summary>
public static class ControlBridgeConfig
{
    /// <summary>What every agent is told when the control tools are available.</summary>
    public const string Hint = "\n\nMCP server \"trex_control\" operates T-Rex for the user: panel_open/panel_close, browser_open/browser_search/browser_read/browser_close (embedded browser), "
        + "file_open (show a .mp4, .glb, .pdf, .html or .docx), terminal_run (visible terminal tab), tools_list/tool_status/tool_install/install_request (you can only request an install; T-Rex decides and may ask the user). Use it instead of asking the user to do these by hand.";

    /// <summary>The variable that points OpenCode at the configuration file T-Rex writes for it.</summary>
    public const string OpenCodeConfigVariable = "OPENCODE_CONFIG";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Written = new(StringComparer.Ordinal);
    private static int _swept;

    /// <summary>
    /// The control entry for OpenCode, written in T-Rex's own data folder, and the path OpenCode is pointed at with
    /// <see cref="OpenCodeConfigVariable"/>. Nothing of T-Rex's is written into the person's project, so the entry never shows up in their
    /// changes, in their version control, or as a file they did not create. Null when the file cannot be written.
    /// </summary>
    public static string? OpenCodeConfig(string project, McpServerSpec spec, string tokenFolder)
    {
        if (Environment(spec, project, "opencode", tokenFolder) is not { } environment) return null;
        // One shape for both versions. OpenCode 1 reads a server's name directly under "mcp" with "enabled"; OpenCode 2 normalises exactly
        // this shape into "mcp"."servers"."<name>" with "disabled": false (checked on 2.4.6, where `opencode debug config` shows the
        // normalised entry), and cannot read the v2 shape the other way round: a v1 binary ignores "mcp"."servers" entirely. So the v1
        // shape is the only one both accept, and a misdetected or downgraded install cannot silently lose the bridge.
        var entry = new JsonObject
        {
            ["type"] = "local",
            ["command"] = new JsonArray(new[] { spec.Command }.Concat(spec.Arguments).Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
            ["environment"] = environment,
            ["enabled"] = true,
        };
        var path = Path.Combine(Path.GetFullPath(tokenFolder), $"opencode-{Key(project, "opencode")}.json");
        return Document(path, "mcp", entry) ? path : null;
    }

    /// <summary>
    /// Removes the control entry earlier versions of T-Rex wrote into a project: "mcp"."trex_control" in opencode.json and
    /// "mcpServers"."trex_control" in .agents/mcp_config.json. Every other entry and setting is left as it was, a file that held nothing
    /// else is deleted, and a file T-Rex cannot read safely is left alone. Returns the files it changed.
    /// </summary>
    public static IReadOnlyList<string> RemoveProjectEntries(string project)
    {
        var changed = new List<string>();
        foreach (var (path, section) in new[]
        {
            (Path.Combine(project, "opencode.json"), "mcp"),
            (Path.Combine(project, ".agents", "mcp_config.json"), "mcpServers"),
        })
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null) continue;
                if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) continue;
                if (root[section] is not JsonObject servers || !servers.Remove(TrexControlBridge.ServerName)) continue;
                if (servers.Count == 0) root.Remove(section);
                if (root.Count == 0) { File.Delete(path); changed.Add(path); continue; }
                var temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
                File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
                File.Move(temp, path, true);
                changed.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
        }
        return changed;
    }

    /// <summary>Deletes every file this run wrote, so nothing is left naming a pipe that no longer exists.</summary>
    public static void Forget()
    {
        foreach (var path in Written.Keys)
        {
            Written.TryRemove(path, out _);
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }

    /// <summary>Deletes control files older than this process, left behind by a run that ended without cleaning up.</summary>
    private static void Sweep(string tokenFolder)
    {
        if (Interlocked.Exchange(ref _swept, 1) != 0) return;
        try
        {
            var started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
            foreach (var file in Directory.EnumerateFiles(tokenFolder, "control-*.token").Concat(Directory.EnumerateFiles(tokenFolder, "opencode-*.json")))
                if (File.GetLastWriteTimeUtc(file) < started) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    /// <summary>A stable name for one project and one agent: the same pair always shares its control files.</summary>
    private static string Key(string project, string agent) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToLowerInvariant() + "|" + agent)))[..16];

    /// <param name="refused">Told why, when the file would land outside the project (a linked .agents folder).</param>
    /// <param name="write">False for a call that only reads: the project file is used only when it already holds the current entry, and nothing is written.</param>
    public static bool EnsureAntigravity(string project, McpServerSpec spec, string tokenFolder, Action<string>? refused = null, bool write = true)
    {
        var path = Path.Combine(project, ".agents", "mcp_config.json");
        if (OutsideProject(project, path) is { } reason) { refused?.Invoke(reason); return false; }
        if (Environment(spec, project, "antigravity", tokenFolder) is not { } environment) return false;
        var entry = new JsonObject
        {
            ["command"] = spec.Command,
            ["args"] = new JsonArray(spec.Arguments.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
            ["env"] = environment,
            ["timeoutSeconds"] = 180,
        };
        return Merge(path, "mcpServers", entry, write);
    }

    /// <summary>
    /// The entry's environment: every value except the token, plus the path of the token file. The token file is per project and agent, outside
    /// the project, so the project file stays the same from request to request and never holds the secret. Null when the file cannot be written.
    /// </summary>
    private static JsonObject? Environment(McpServerSpec spec, string project, string agent, string tokenFolder)
    {
        var environment = new JsonObject();
        foreach (var (name, value) in spec.SecretEnvironment.Where(pair => pair.Key != TrexControlBridge.TokenVariable)) environment[name] = value;
        if (spec.SecretEnvironment.GetValueOrDefault(TrexControlBridge.TokenVariable) is not { Length: > 0 } token) return environment;
        try
        {
            // A token folder inside the project would put the secret back into project content.
            var root = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if ((Path.GetFullPath(tokenFolder) + Path.DirectorySeparatorChar).StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) return null;
            Directory.CreateDirectory(tokenFolder);
            Platform.SecureFile.RestrictDirectory(tokenFolder);
            var key = Key(project, agent);
            var file = Path.Combine(Path.GetFullPath(tokenFolder), $"control-{key}.token");
            Sweep(tokenFolder);
            var temp = file + "." + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, token);
            Platform.SecureFile.RestrictFile(temp);
            File.Move(temp, file, true);
            Written[file] = 0;
            environment[TrexControlBridge.TokenFileVariable] = file;
            return environment;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>
    /// Why <paramref name="path"/> would not be written inside <paramref name="project"/>, or null. Every folder between the project and the
    /// file must be a real folder, not a link or junction: a linked folder would move the write (and the entry) somewhere else.
    /// </summary>
    internal static string? OutsideProject(string project, string path)
    {
        var root = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return $"The T-Rex control entry was not written: {relative} is outside the project.";
        var folder = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar)[..^1])
        {
            folder = Path.Combine(folder, part);
            if (Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget is not null)
                return $"The T-Rex control entry was not written: the project's {Path.GetRelativePath(root, folder)} folder is a link, so the file would be written outside the project.";
            if (File.Exists(folder)) return $"The T-Rex control entry was not written: {Path.GetRelativePath(root, folder)} is a file, not a folder.";
        }
        return null;
    }

    /// <summary>Writes a configuration file holding only the one entry, readable by the user alone. False when it cannot be written.</summary>
    private static bool Document(string path, string section, JsonObject entry)
    {
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(folder);
            Platform.SecureFile.RestrictDirectory(folder);
            var root = new JsonObject { [section] = new JsonObject { [TrexControlBridge.ServerName] = entry } };
            var temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            Platform.SecureFile.RestrictFile(temp);
            File.Move(temp, path, true);
            Written[path] = 0;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return false; }
    }

    private static bool Merge(string path, string section, JsonObject entry, bool write = true)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null || Directory.Exists(path)) return false;
            JsonObject root;
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length > 1_000_000) return false;
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException(); // strict: a file with comments is never rewritten
            }
            else root = [];
            if (root[section] is not null && root[section] is not JsonObject) return false;
            var servers = root[section] as JsonObject ?? new JsonObject();
            if (servers[TrexControlBridge.ServerName] is JsonNode existing && existing.ToJsonString() == entry.ToJsonString()) return true;
            if (!write) return false;
            servers[TrexControlBridge.ServerName] = entry;
            root[section] = servers;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return false; }
    }
}
