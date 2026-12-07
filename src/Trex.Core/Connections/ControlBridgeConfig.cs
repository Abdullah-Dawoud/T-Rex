using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;

namespace Trex.Core.Connections;

/// <summary>
/// Gives agents that read their MCP servers from a project file (OpenCode: opencode.json, Antigravity: .agents/mcp_config.json) the T-Rex control server.
/// Only the "trex_control" entry is written. Every other entry and setting is preserved, and a file T-Rex cannot read safely is left alone.
/// The bridge token never goes into the project file: it is written to a file under T-Rex's data folder (readable only by the user), and
/// the project entry names that file in TREX_CONTROL_TOKEN_FILE, which the relay reads when the token variable is not set.
/// </summary>
public static class ControlBridgeConfig
{
    /// <summary>What every agent is told when the control tools are available.</summary>
    public const string Hint = "\n\nMCP server \"trex_control\" operates T-Rex for the user: panel_open/panel_close, browser_open/browser_search/browser_read/browser_close (embedded browser), "
        + "file_open (show a .mp4, .glb, .pdf, .html or .docx), terminal_run (visible terminal tab), tools_list/tool_status/tool_install/install_request (you can only request an install; T-Rex decides and may ask the user). Use it instead of asking the user to do these by hand.";

    /// <param name="refused">Told why, when the file would land outside the project (a linked folder on the way to it).</param>
    /// <param name="write">False for a call that only reads: the project file is used only when it already holds the current entry, and nothing is written.</param>
    public static bool EnsureOpenCode(string project, McpServerSpec spec, string tokenFolder, Action<string>? refused = null, bool write = true)
    {
        var path = Path.Combine(project, "opencode.json");
        if (OutsideProject(project, path) is { } reason) { refused?.Invoke(reason); return false; }
        if (Environment(spec, project, "opencode", tokenFolder) is not { } environment) return false;
        var entry = new JsonObject
        {
            ["type"] = "local",
            ["command"] = new JsonArray(new[] { spec.Command }.Concat(spec.Arguments).Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
            ["environment"] = environment,
            ["enabled"] = true,
        };
        return Merge(path, "mcp", entry, write);
    }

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
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToLowerInvariant() + "|" + agent)))[..16];
            var file = Path.Combine(Path.GetFullPath(tokenFolder), $"control-{key}.token");
            var temp = file + "." + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, token);
            Platform.SecureFile.RestrictFile(temp);
            File.Move(temp, file, true);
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
