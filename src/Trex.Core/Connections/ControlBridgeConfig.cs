using System.Text;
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
    public const string Hint = "\n\nThe trex_control tools act inside T-Rex for you: side panel, browser, file viewer, terminal, tools, helper chats, connections. What the person wants opened or shown appears in T-Rex's own panel. browser_look, browser_click and browser_type use a page as a person does; opening a ready-made address is not typing or clicking. When one way fails, another tool often works. ability_find knows every skill and tool here, thousands of free ones and ready combinations for whole jobs: one question holds all your needs and answers at once, and a tool made for the job usually beats a substitute built by hand. The lightest that fits is usually enough; large installs and unused skills cost time and tokens. Publishing, sending, paying and deleting wait for the person's yes. A helper chat starts from nothing, so it pays off only for large separate work, and its result is yours to answer for.";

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
        if (spec.IsRemote)
        {
            // T-Rex serving the tools itself over HTTP: OpenCode starts nothing. The token sits in this file, which only the user can read.
            var remote = Path.Combine(Path.GetFullPath(tokenFolder), $"opencode-{Key(project, "opencode")}.json");
            return Document(remote, "mcp", OpenCodeRemoteEntry(spec), spec.Name) ? remote : null;
        }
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
        return Document(path, "mcp", entry, spec.Name) ? path : null;
    }

    /// <summary>One file with every server T-Rex answers for a single OpenCode run. The caller deletes it when the run ends. Null when it cannot be written.</summary>
    internal static string? OpenCodeRunConfig(IEnumerable<McpServerSpec> servers, string folder)
    {
        var path = Path.Combine(Path.GetFullPath(folder), "opencode-run-" + Guid.NewGuid().ToString("N") + ".json");
        var entries = new JsonObject();
        foreach (var server in servers) entries[server.Name] = OpenCodeRemoteEntry(server);
        return DocumentAll(path, "mcp", entries) ? path : null;
    }

    /// <summary>OpenCode's entry for a server T-Rex serves over HTTP: its address and the bearer token in the Authorization header.</summary>
    public static JsonObject OpenCodeRemoteEntry(McpServerSpec spec)
    {
        var headers = new JsonObject();
        if (spec.BearerEnvironmentVariable is { Length: > 0 } bearer && spec.SecretEnvironment.GetValueOrDefault(bearer) is { Length: > 0 } token)
            headers["Authorization"] = "Bearer " + token;
        return new JsonObject { ["type"] = "remote", ["url"] = spec.Url, ["headers"] = headers, ["enabled"] = true };
    }

    /// <summary>
    /// Removes the control entry earlier versions of T-Rex wrote into a project: "mcp"."trex_control" in opencode.json and
    /// "mcpServers"."trex_control" in .agents/mcp_config.json. The entry is cut out of the text as it stands, so the person's own
    /// indentation, key order and line endings survive untouched; a section that held only the entry goes with it, a file that held nothing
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
            string? temp = null;
            try
            {
                if (!File.Exists(path) || new FileInfo(path).LinkTarget is not null) continue;
                var text = File.ReadAllText(path);
                if (RemoveProperty(text, section, TrexControlBridge.ServerName) is not { } withoutEntry) continue;
                var result = IsEmptyObject(withoutEntry, section) ? RemoveProperty(withoutEntry, null, section) ?? withoutEntry : withoutEntry;
                if (IsEmptyObject(result, null)) { File.Delete(path); changed.Add(path); continue; }
                temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
                File.WriteAllText(temp, result);
                File.Move(temp, path, true);
                changed.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
            finally { Discard(temp); }
        }
        return changed;
    }

    /// <summary>
    /// <paramref name="json"/> without the property <paramref name="name"/> inside the object at <paramref name="parent"/> (the root when it
    /// is null), or null when there is no such property. Only the property's own bytes and one comma are removed, so every other byte of the
    /// file is left exactly as the person wrote it.
    /// </summary>
    private static string? RemoveProperty(string json, string? parent, string name)
    {
        long nameStart = -1, valueEnd = -1;
        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var propertyStart = (long)reader.TokenStartIndex;
                var property = reader.GetString()!;
                reader.Read();
                if (parent is null ? property == name : property == parent)
                {
                    if (parent is null)
                    {
                        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
                        nameStart = propertyStart; valueEnd = (long)reader.BytesConsumed;
                        break;
                    }
                    if (reader.TokenType != JsonTokenType.StartObject) return null;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        var innerStart = (long)reader.TokenStartIndex;
                        var inner = reader.GetString()!;
                        reader.Read();
                        if (inner == name)
                        {
                            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
                            nameStart = innerStart; valueEnd = (long)reader.BytesConsumed;
                            break;
                        }
                        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
                    }
                    break;
                }
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
            }
        }
        catch (JsonException) { return null; }
        if (nameStart < 0) return null;
        // One comma goes with the property, so what is left is still valid JSON.
        var start = nameStart;
        var end = valueEnd;
        var before = start - 1;
        while (before >= 0 && IsJsonSpace(bytes[before])) before--;
        if (before >= 0 && bytes[before] == (byte)',') start = before;
        else
        {
            // The entry is the first property: the comma that follows it goes, with the rest of its line, so the next line keeps its place.
            var after = end;
            while (after < bytes.Length && IsJsonSpace(bytes[after])) after++;
            if (after < bytes.Length && bytes[after] == (byte)',')
            {
                end = after + 1;
                while (end < bytes.Length && bytes[end] is (byte)' ' or (byte)'\t') end++;
                if (end < bytes.Length && bytes[end] == (byte)'\r') end++;
                if (end < bytes.Length && bytes[end] == (byte)'\n') end++;
            }
            while (start > 0 && bytes[start - 1] is (byte)' ' or (byte)'\t') start--;
        }
        return Encoding.UTF8.GetString(bytes, 0, (int)start) + Encoding.UTF8.GetString(bytes, (int)end, bytes.Length - (int)end);
    }

    private static bool IsJsonSpace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    /// <summary>True when the object at <paramref name="section"/> (the root when it is null) has no properties left.</summary>
    private static bool IsEmptyObject(string json, string? section)
    {
        try
        {
            return JsonNode.Parse(json) is JsonObject root && (section is null ? root : root[section]) is JsonObject { Count: 0 };
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Deletes a temp file this call wrote beside a person's file, whether the write finished or not.</summary>
    private static void Discard(string? temp)
    {
        if (temp is null) return;
        try { if (File.Exists(temp)) File.Delete(temp); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
    private static bool Document(string path, string section, JsonObject entry, string name = TrexControlBridge.ServerName) =>
        DocumentAll(path, section, new JsonObject { [name] = entry });

    private static bool DocumentAll(string path, string section, JsonObject entries)
    {
        string? temp = null;
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(folder);
            Platform.SecureFile.RestrictDirectory(folder);
            var root = new JsonObject { [section] = entries };
            temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            Platform.SecureFile.RestrictFile(temp);
            File.Move(temp, path, true);
            Written[path] = 0;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return false; }
        finally { Discard(temp); }
    }

    private static bool Merge(string path, string section, JsonObject entry, bool write = true)
    {
        string? temp = null;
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
            temp = path + ".trex-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(temp, path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return false; }
        finally { Discard(temp); }
    }
}
