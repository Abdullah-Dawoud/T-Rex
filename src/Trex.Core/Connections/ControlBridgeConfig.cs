using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Agents;

namespace Trex.Core.Connections;

/// <summary>
/// Gives agents that read their MCP servers from a project file (OpenCode: opencode.json, Antigravity: .agents/mcp_config.json) the T-Rex control server.
/// Only the "trex_control" entry is written. Every other entry and setting is preserved, and a file T-Rex cannot read safely is left alone.
/// </summary>
public static class ControlBridgeConfig
{
    /// <summary>What every agent is told when the control tools are available.</summary>
    public const string Hint = "\n\nMCP server \"trex_control\" operates T-Rex for the user: panel_open/panel_close, browser_open/browser_search/browser_read/browser_close (embedded browser), "
        + "file_open (show a .mp4, .glb, .pdf, .html or .docx), terminal_run (visible terminal tab), tools_list/tool_status/tool_install/install_request (you can only request an install; T-Rex decides and may ask the user). Use it instead of asking the user to do these by hand.";

    public static bool EnsureOpenCode(string project, McpServerSpec spec)
    {
        var path = Path.Combine(project, "opencode.json");
        var entry = new JsonObject
        {
            ["type"] = "local",
            ["command"] = new JsonArray(new[] { spec.Command }.Concat(spec.Arguments).Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
            ["environment"] = Environment(spec),
            ["enabled"] = true,
        };
        return Merge(path, "mcp", entry);
    }

    public static bool EnsureAntigravity(string project, McpServerSpec spec)
    {
        var path = Path.Combine(project, ".agents", "mcp_config.json");
        var entry = new JsonObject
        {
            ["command"] = spec.Command,
            ["args"] = new JsonArray(spec.Arguments.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray()),
            ["env"] = Environment(spec),
            ["timeoutSeconds"] = 180,
        };
        return Merge(path, "mcpServers", entry);
    }

    private static JsonObject Environment(McpServerSpec spec)
    {
        var environment = new JsonObject();
        foreach (var (name, value) in spec.SecretEnvironment) environment[name] = value;
        return environment;
    }

    private static bool Merge(string path, string section, JsonObject entry)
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
