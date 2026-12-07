using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Settings;

/// <summary>
/// Settings schema migrations. Each step upgrades exactly one version so a
/// file from any older release reaches the current schema. Add a new step for
/// every schema change; never edit an old step.
/// </summary>
/// <summary>The migration chain ended below the current schema: a step for a newer schema is missing.</summary>
public sealed class MigrationIncompleteException(int reached, int target)
    : Exception($"Settings migration reached schema {reached}, but this T-Rex needs schema {target}. A migration step is missing.")
{
    public int Reached { get; } = reached;
    public int Target { get; } = target;
}

public static class Migrations
{
    public static TrexSettings Run(JsonObject node, int fromSchema, AppPaths paths, TrexLog? log) =>
        Run(node, fromSchema, paths, log, TrexSettings.CurrentSchema);

    /// <summary>Runs every step and fails when the chain does not end at <paramref name="targetSchema"/> (a step is missing).</summary>
    internal static TrexSettings Run(JsonObject node, int fromSchema, AppPaths paths, TrexLog? log, int targetSchema)
    {
        var schema = fromSchema;
        if (schema < 4) { node = FromPowerShellEdition(node, paths, log); schema = 4; }
        if (schema < 5) { node = V4ToV5(node); schema = 5; }
        if (schema < 6) { node = V5ToV6(node); schema = 6; }
        if (schema < 7) { node = V6ToV7(node); schema = 7; }
        if (schema < 8) { node = V7ToV8(node); schema = 8; }
        if (schema != targetSchema) throw new MigrationIncompleteException(schema, targetSchema);
        return node.Deserialize<TrexSettings>(Json.Options) ?? new TrexSettings();
    }

    internal static JsonObject V7ToV8(JsonObject node)
    {
        node["custom_job_teams"] ??= new JsonArray();
        node["department_overrides"] ??= new JsonObject();
        return node;
    }

    /// <summary>Retire the hidden efficiency mode so old values cannot change new requests.</summary>
    internal static JsonObject V6ToV7(JsonObject node)
    {
        node.Remove("efficiency");
        return node;
    }

    /// <summary>
    /// 2.3 adds the approval mode and per-capability permissions. "Allow
    /// commands" moves into the permissions; the approval mode starts at Smart.
    /// </summary>
    internal static JsonObject V4ToV5(JsonObject node)
    {
        var allowCommands = node["approvals"]?["allow_commands"] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : true;
        if (node["permissions"] is not JsonObject permissions) node["permissions"] = permissions = new JsonObject();
        permissions["run_commands"] = allowCommands;
        return node;
    }

    /// <summary>
    /// 2.5 makes the workspace panel optional: it starts as a slim rail beside the
    /// chat and opens when the user wants it. Its width is kept.
    /// </summary>
    internal static JsonObject V5ToV6(JsonObject node)
    {
        node["workspace_panel_open"] = false;
        return node;
    }

    /// <summary>
    /// Schemas 1 to 3 were written by the Windows PowerShell edition of T-Rex
    /// (flat keys: leader, codex_share, codex_model, codex_task_sandbox, ...).
    /// Its project list (projects.json) becomes per-project profiles.
    /// </summary>
    internal static JsonObject FromPowerShellEdition(JsonObject old, AppPaths paths, TrexLog? log)
    {
        string S(string key) => old[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        int? I(string key) => old[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
        bool? B(string key) => old[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;
        List<string> L(string key) => old[key] is JsonArray array ? array.Select(item => item?.ToString() ?? "").Where(item => item.Length > 0).ToList() : [];

        var settings = new TrexSettings
        {
            FirstRunComplete = B("first_run_complete") ?? S("last_project").Length > 0,
            LastProject = S("last_project"),
            RecentProjects = L("recent_projects"),
            Leader = S("leader").ToLowerInvariant() switch { "antigravity" => "antigravity", "codex" => "codex", _ => "auto" },
            Theme = S("theme").ToLowerInvariant() switch { "dark" => ThemeChoice.Dark, "light" => ThemeChoice.Light, _ => ThemeChoice.System },
            CheckForUpdates = B("check_updates") ?? true,
            StartWithSystem = B("start_with_windows") ?? false,
            LaunchMinimized = B("launch_minimized") ?? false,
        };
        if (settings.LastProject.Length > 0 && !settings.RecentProjects.Contains(settings.LastProject)) settings.RecentProjects.Insert(0, settings.LastProject);
        var enabled = L("enabled_agents");
        if (enabled.Count > 0) settings.EnabledAgents = enabled.Select(item => item.ToLowerInvariant()).ToList();
        if (I("max_sessions") is { } max) settings.Sessions.MaxSessions = max;
        var timeout = Math.Max(I("codex_timeout_seconds") ?? 0, I("antigravity_timeout_seconds") ?? 0);
        if (timeout > 0) settings.AgentTimeoutMinutes = (int)Math.Ceiling(timeout / 60.0);

        var strategy = S("strategy");
        var codexShare = I("codex_share");
        if (strategy.Equals("Balanced", StringComparison.OrdinalIgnoreCase)) settings.Routing = RoutingPreset.Balanced;
        else if (codexShare is { } share)
        {
            // Work shares were removed: an old split is read as Automatic routing.
            settings.Routing = RoutingPreset.Automatic;
        }

        settings.AgentOptions["codex"] = new AgentOptions
        {
            Model = S("codex_model"), Effort = S("codex_effort"),
            // The old default kept Codex read-only unless the user chose workspace-write.
            AllowWrites = S("codex_task_sandbox").Equals("workspace-write", StringComparison.OrdinalIgnoreCase),
        };
        settings.AgentOptions["antigravity"] = new AgentOptions { Model = S("antigravity_model"), Effort = S("antigravity_effort") };

        ImportProjectList(paths, log);
        return (JsonNode.Parse(JsonSerializer.Serialize(settings, Json.Options)) as JsonObject)!;
    }

    private static void ImportProjectList(AppPaths paths, TrexLog? log)
    {
        var file = Path.Combine(paths.DataRoot, "projects.json");
        if (!File.Exists(file)) return;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file))?["projects"] is not JsonArray projects) return;
            var store = new SettingsStore(paths, log);
            foreach (var item in projects)
            {
                var path = item?["path"]?.ToString();
                if (string.IsNullOrWhiteSpace(path)) continue;
                var profile = store.LoadProject(path);
                if (item?["name"]?.ToString() is { Length: > 0 } name) profile.Name = name;
                store.SaveProject(profile);
            }
            File.Move(file, Path.Combine(paths.DataRoot, "projects.v1-imported.json"), overwrite: true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { log?.Error("project_list_import_failed", ex); }
    }
}
