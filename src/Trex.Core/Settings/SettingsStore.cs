using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Settings;

/// <summary>
/// Loads and saves settings, project profiles and crash-recovery state.
/// Settings carry a schema version; older files are migrated step by step
/// after a backup. A damaged file is kept aside and defaults are used, so a bad
/// file never stops T-Rex from starting.
/// </summary>
public sealed class SettingsStore
{
    private readonly AppPaths _paths;
    private readonly TrexLog? _log;
    private readonly object _lock = new();
    private string _writeBlockReason = "";

    public SettingsStore(AppPaths paths, TrexLog? log = null)
    {
        _paths = paths;
        _log = log;
    }

    /// <summary>Problems found while loading (shown in Diagnostics and fixed by Repair).</summary>
    public List<string> LoadIssues { get; } = [];

    /// <summary>
    /// True when the settings in use came from the user's own settings file. False means defaults are in use because the file was missing,
    /// unreadable or damaged, which is what callers check before they let a default delete anything.
    /// </summary>
    public bool LoadedFromFile { get; private set; }

    public TrexSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_paths.Settings)) return Normalize(new TrexSettings());
            string text;
            try { text = EarlierNames.Upgrade(File.ReadAllText(_paths.Settings)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LoadIssues.Add($"Settings could not be read ({ex.Message}); defaults are in use.");
                return Normalize(new TrexSettings());
            }
            try
            {
                var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                    ?? throw new JsonException("Settings file is not a JSON object.");
                LoadedFromFile = true;
                var schema = node["schema_version"]?.GetValue<int>() ?? 0;
                PreserveInvalidDepartments(node);
                PreserveInvalidRecovery(node);
                if (schema > TrexSettings.CurrentSchema)
                {
                    _writeBlockReason = $"Settings require a newer T-Rex (schema {schema}). This profile is read-only; use a compatible version or restore an explicit backup.";
                    LoadIssues.Add(_writeBlockReason);
                    return Normalize(node.Deserialize<TrexSettings>(Json.Options) ?? new TrexSettings());
                }
                if (schema < TrexSettings.CurrentSchema)
                {
                    if (Backup("before-migration") is null)
                    {
                        _writeBlockReason = "Settings migration stopped because its safety backup could not be created. Repair storage access before saving this profile.";
                        LoadIssues.Add(_writeBlockReason);
                        return Normalize(node.Deserialize<TrexSettings>(Json.Options) ?? new TrexSettings());
                    }
                    TrexSettings migrated;
                    try { migrated = Migrations.Run(node, schema, _paths, _log); }
                    catch (MigrationIncompleteException incomplete)
                    {
                        // Never stamp a file as current when it was not migrated to it: keep the profile read-only and say why.
                        _log?.Error("settings_migration_incomplete", incomplete);
                        _writeBlockReason = incomplete.Message + " This profile is read-only until T-Rex is repaired; your settings file was not changed.";
                        LoadIssues.Add(_writeBlockReason);
                        return Normalize(node.Deserialize<TrexSettings>(Json.Options) ?? new TrexSettings());
                    }
                    var settings = Normalize(migrated);
                    Save(settings);
                    _log?.Write("settings_migrated", new { from = schema, to = TrexSettings.CurrentSchema });
                    return settings;
                }
                return Normalize(node.Deserialize<TrexSettings>(Json.Options) ?? new TrexSettings());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                var aside = _paths.Settings + $".damaged-{DateTime.UtcNow:yyyyMMddHHmmss}";
                var kept = true;
                try { File.Copy(_paths.Settings, aside, overwrite: true); }
                catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { kept = false; }
                _log?.Error("settings_damaged", ex);
                var fresh = Normalize(new TrexSettings { FirstRunComplete = true });
                if (!kept)
                {
                    // The damaged file is the only copy: do not replace it, and keep this profile read-only for the session.
                    _writeBlockReason = "Settings were damaged and the settings folder cannot be written, so T-Rex is using defaults for this session only. "
                        + "The damaged file was left in place. Check access to the settings folder, then restart T-Rex.";
                    LoadIssues.Add(_writeBlockReason);
                    return fresh;
                }
                LoadIssues.Add($"Settings were damaged and have been reset. The old file was kept as {Path.GetFileName(aside)}.");
                try { Save(fresh); }
                catch (Exception save) when (save is IOException or UnauthorizedAccessException)
                {
                    _log?.Error("settings_reset_save_failed", save);
                    LoadIssues.Add("The reset settings could not be saved, so T-Rex is using defaults for this session only. Check access to the settings folder.");
                }
                return fresh;
            }
        }
    }

    public void Save(TrexSettings settings)
    {
        lock (_lock)
        {
            if (_writeBlockReason.Length > 0) throw new InvalidOperationException(_writeBlockReason);
            settings.SchemaVersion = TrexSettings.CurrentSchema;
            Json.WriteFile(_paths.Settings, settings);
        }
    }

    private void PreserveInvalidRecovery(JsonObject settings)
    {
        if (!settings.TryGetPropertyValue("recovery", out var record)) return;
        try
        {
            var policy = record?.Deserialize<Trex.Core.Orchestration.RecoveryPolicy>(Json.Options);
            if (policy is null || !Enum.IsDefined(policy.Mode) || policy.Grants is null || policy.Grants.Count > 50
                || policy.Grants.Any(grant => grant is null || grant.Destination is null || grant.Project is null
                    || grant.Destination.Agent is null || grant.Destination.Account is null || grant.Destination.Endpoint is null || grant.Destination.Model is null
                    || !Enum.IsDefined(grant.Destination.Privacy) || grant.Operations is null || grant.Operations.Any(operation => !Enum.IsDefined(operation))
                    || grant.MaximumAdditionalRuns is < 1 or > 10)) throw new JsonException("Invalid recovery policy");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            settings["invalid_recovery_policy"] = record?.DeepClone();
            settings.Remove("recovery");
            LoadIssues.Add("Agent recovery policy was invalid or from a newer version. It was preserved; Ask before switching is in use without grants.");
        }
    }

    private void PreserveInvalidDepartments(JsonObject settings)
    {
        if (settings["custom_job_teams"] is not JsonArray records) return;
        var invalid = settings["invalid_job_team_records"] as JsonArray ?? new JsonArray();
        var valid = new JsonArray();
        foreach (var record in records)
        {
            try
            {
                var team = record?.Deserialize<Trex.Core.Teams.JobTeam>(Json.Options);
                if (team is null || string.IsNullOrWhiteSpace(team.Id) || string.IsNullOrWhiteSpace(team.Name) || team.Roles is null || team.Requirements is null || team.MemoryProfile is null)
                    throw new JsonException("Invalid department fields");
                valid.Add(record!.DeepClone());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                invalid.Add(record?.DeepClone());
                LoadIssues.Add("A custom department could not be loaded. Its original record is retained for repair; other settings are unchanged.");
            }
        }
        settings["custom_job_teams"] = valid;
        settings["invalid_job_team_records"] = invalid.DeepClone();
    }

    /// <summary>Repairs invalid values without losing valid ones.</summary>
    public static TrexSettings Normalize(TrexSettings settings)
    {
        settings.TextScale = Math.Clamp(double.IsFinite(settings.TextScale) ? settings.TextScale : 1.0, 0.85, 1.6);
        settings.EnabledAgents = settings.EnabledAgents.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.ToLowerInvariant()).Distinct().ToList();
        settings.MaxParallelTasks = Math.Clamp(settings.MaxParallelTasks, 1, 8);
        settings.AgentTimeoutMinutes = Math.Clamp(settings.AgentTimeoutMinutes, 2, 120);
        settings.RecentProjects = settings.RecentProjects.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).Take(15).ToList();
        settings.Sessions ??= new SessionSettings();
        settings.Sessions.RetentionDays = Math.Max(0, settings.Sessions.RetentionDays);
        settings.Sessions.MaxSessions = Math.Clamp(settings.Sessions.MaxSessions, 10, 10000);
        settings.Approvals ??= new ApprovalPolicy();
        settings.Approvals.Saved = (settings.Approvals.Saved ?? []).Where(grant => grant is not null && !string.IsNullOrWhiteSpace(grant.Project) && !string.IsNullOrWhiteSpace(grant.Capability)
            && grant.Provider is not null && grant.Scope is Trex.Core.Orchestration.ApprovalScope.Project or Trex.Core.Orchestration.ApprovalScope.ProviderInProject or Trex.Core.Orchestration.ApprovalScope.AskEveryTime)
            .Select(grant => grant with { Label = grant.Label ?? "", ProviderLabel = grant.ProviderLabel ?? "", SessionId = "", TaskId = "", Id = string.IsNullOrWhiteSpace(grant.Id) ? Guid.NewGuid().ToString("N") : grant.Id }).ToList();
        settings.Notifications ??= new NotificationSettings();
        settings.TimeLimits ??= new ExecutionLimitSettings();
        settings.Notifications.MinimumSeconds = Math.Max(0, settings.Notifications.MinimumSeconds);
        settings.Notifications.SoundVolume = Math.Clamp(settings.Notifications.SoundVolume, 0, 100);
        if (settings.Notifications.CompletionSound is not ("chime" or "bell")) settings.Notifications.CompletionSound = "chime";
        settings.Privacy ??= new PrivacySettings();
        settings.Recovery ??= new Trex.Core.Orchestration.RecoveryPolicy();
        settings.Recovery.Grants ??= [];
        settings.AgentOptions ??= new();
        foreach (var id in new[] { "codex", "antigravity", "claude-code", "gemini-cli", "ollama" })
            if (!settings.AgentOptions.ContainsKey(id)) settings.AgentOptions[id] = new AgentOptions();
        settings.Teams ??= [];
        settings.CustomJobTeams ??= [];
        settings.DepartmentOverrides ??= new();
        settings.Teams = settings.Teams.Where(team => !string.IsNullOrWhiteSpace(team.Id)).GroupBy(team => team.Id).Select(group => group.First()).ToList();
        if (settings.Routing == RoutingPreset.Custom) settings.Routing = RoutingPreset.Automatic;
        settings.QualityOrder ??= [];
        OrchestrationRoles.Normalize(settings);
        return settings;
    }

    public void AddRecentProject(TrexSettings settings, string path)
    {
        settings.LastProject = path;
        settings.RecentProjects = new[] { path }.Concat(settings.RecentProjects.Where(item => !item.Equals(path, StringComparison.OrdinalIgnoreCase))).Take(15).ToList();
    }

    // ------------------------------------------------------------ projects

    private string ProfilePath(string projectPath)
    {
        var key = Path.GetFullPath(projectPath).TrimEnd('/', '\\');
        if (OperatingSystem.IsWindows()) key = key.ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        return Path.Combine(_paths.Projects, hash + ".json");
    }

    public ProjectProfile LoadProject(string projectPath)
    {
        try
        {
            if (Json.ReadFile<ProjectProfile>(ProfilePath(projectPath)) is { } profile) return profile;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { _log?.Error("project_profile_damaged", ex); }
        return new ProjectProfile { Path = Path.GetFullPath(projectPath), Name = new DirectoryInfo(projectPath).Name };
    }

    public void SaveProject(ProjectProfile profile) => Json.WriteFile(ProfilePath(profile.Path), profile);

    public IReadOnlyList<ProjectProfile> AllProjects()
    {
        if (!Directory.Exists(_paths.Projects)) return [];
        var list = new List<ProjectProfile>();
        foreach (var file in Directory.GetFiles(_paths.Projects, "*.json"))
        {
            try { if (Json.ReadFile<ProjectProfile>(file) is { } profile) list.Add(profile); }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return list.OrderByDescending(profile => profile.LastOpened).ToList();
    }

    public void RemoveProject(string projectPath)
    {
        var file = ProfilePath(projectPath);
        if (File.Exists(file)) File.Delete(file);
    }

    // --------------------------------------------------------------- state

    public AppState LoadState()
    {
        try { return Json.ReadFile<AppState>(_paths.State) ?? new AppState(); }
        catch (Exception ex) when (ex is JsonException or IOException) { return new AppState(); }
    }

    public void SaveState(AppState state)
    {
        try { Json.WriteFile(_paths.State, state); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("state_save_failed", ex); }
    }

    // -------------------------------------------------- export and backup

    /// <summary>
    /// Settings, project profiles and the installed-skill list. Secrets are
    /// never included (they stay in the OS secure store).
    /// </summary>
    public JsonObject Export(bool includeProjects, IEnumerable<string>? installedSkills = null)
    {
        var export = new JsonObject
        {
            ["format"] = "trex-settings-export",
            ["format_version"] = 1,
            ["exported_at"] = DateTime.UtcNow.ToString("o"),
            ["settings"] = JsonSerializer.SerializeToNode(Load(), Json.Options),
        };
        if (includeProjects) export["projects"] = JsonSerializer.SerializeToNode(AllProjects(), Json.Options);
        if (installedSkills is not null) export["skills"] = JsonSerializer.SerializeToNode(installedSkills.ToList(), Json.Options);
        return export;
    }

    public void ExportTo(string file, bool includeProjects, IEnumerable<string>? installedSkills = null) =>
        File.WriteAllText(file, Export(includeProjects, installedSkills).ToJsonString(Json.Options), new UTF8Encoding(false));

    /// <summary>What importing a file would change, worked out before anything is written.</summary>
    public sealed record SettingsImportPreview(string Path, bool IncludeProjects, IReadOnlyList<string> Changes, IReadOnlyList<string> Skills, TrexSettings Settings);

    /// <summary>
    /// Reads an export and reports what importing it would change, without writing anything. Permission and grant settings appear in the list like
    /// any other change, so the caller shows them and asks before ApplyImport runs.
    /// </summary>
    public SettingsImportPreview PreviewImport(string file, bool includeProjects)
    {
        if (new FileInfo(file).Length > 5 * 1024 * 1024) throw new InvalidDataException("The file is too large to be a T-Rex settings export.");
        var node = JsonNode.Parse(EarlierNames.Upgrade(File.ReadAllText(file))) as JsonObject ?? throw new InvalidDataException("Not a T-Rex settings export.");
        if ((string?)node["format"] != "trex-settings-export") throw new InvalidDataException("Not a T-Rex settings export.");
        // The same guard as Load: settings from a newer T-Rex would lose the fields this version does not know and be rewritten as current.
        var schema = node["settings"]?["schema_version"]?.GetValue<int>() ?? 0;
        if (schema > TrexSettings.CurrentSchema)
            throw new InvalidDataException($"This export was made by a newer T-Rex (settings schema {schema}; this version reads up to {TrexSettings.CurrentSchema}). "
                + "Importing it here would drop settings this version does not know, so nothing was imported. Update T-Rex, then import it again.");
        // A settings import replaces the live profile, so the previous one has to exist first: an unchecked backup could leave the user with
        // no recoverable copy of the settings the import overwrote.
        if (Backup("before-import") is null)
            throw new InvalidOperationException("The settings could not be imported because the previous settings could not be backed up first. "
                + "Check free storage and access to the T-Rex data folder, then import again. Nothing was changed.");
        var settings = node["settings"]?.Deserialize<TrexSettings>(Json.Options) ?? throw new InvalidDataException("The export has no settings.");
        var normalized = Normalize(settings);
        return new(file, includeProjects, Changed(Load(), normalized), node["skills"]?.Deserialize<List<string>>(Json.Options) ?? [], normalized);
    }

    /// <summary>Applies a preview the user has already been shown and confirmed. Returns the skill ids the export lists.</summary>
    public IReadOnlyList<string> ApplyImport(SettingsImportPreview preview)
    {
        var node = JsonNode.Parse(EarlierNames.Upgrade(File.ReadAllText(preview.Path))) as JsonObject;
        Backup("before-import");
        Save(preview.Settings);
        if (preview.IncludeProjects && node?["projects"] is JsonArray projects)
            foreach (var profile in projects.Deserialize<List<ProjectProfile>>(Json.Options) ?? [])
                if (!string.IsNullOrWhiteSpace(profile.Path)) SaveProject(profile);
        return preview.Skills;
    }

    /// <summary>
    /// The settings an import would change, one line each: permission, grant, connection and preference settings alike, so nothing is applied without
    /// being named first.
    /// </summary>
    public static IReadOnlyList<string> Changed(TrexSettings current, TrexSettings next)
    {
        var before = JsonSerializer.SerializeToNode(current, Json.Options) as JsonObject ?? new JsonObject();
        var after = JsonSerializer.SerializeToNode(next, Json.Options) as JsonObject ?? new JsonObject();
        var changes = new List<string>();
        foreach (var name in before.Select(pair => pair.Key).Concat(after.Select(pair => pair.Key)).Distinct().OrderBy(key => key, StringComparer.Ordinal))
        {
            var old = before[name];
            var now = after[name];
            if (JsonNode.DeepEquals(old, now)) continue;
            changes.Add(old is null ? $"{name}: added"
                : now is null ? $"{name}: removed"
                : old is JsonValue && now is JsonValue ? $"{name}: {old} -> {now}"
                : $"{name}: changed");
        }
        return changes;
    }


    /// <summary>Copies settings, project profiles and the skill list into backups/&lt;time&gt;-&lt;reason&gt;.</summary>
    public string? Backup(string reason)
    {
        try
        {
            var target = Path.Combine(_paths.Backups, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{reason}");
            Directory.CreateDirectory(target);
            if (File.Exists(_paths.Settings)) File.Copy(_paths.Settings, Path.Combine(target, "settings.json"), overwrite: true);
            if (Directory.Exists(_paths.Projects))
            {
                Directory.CreateDirectory(Path.Combine(target, "projects"));
                foreach (var file in Directory.GetFiles(_paths.Projects, "*.json")) File.Copy(file, Path.Combine(target, "projects", Path.GetFileName(file)), overwrite: true);
            }
            var installed = Path.Combine(_paths.Skills, "installed.json");
            if (File.Exists(installed)) File.Copy(installed, Path.Combine(target, "skills-installed.json"), overwrite: true);
            PruneBackups();
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Error("backup_failed", ex);
            return null;
        }
    }

    /// <summary>The newest restore point kept beside the data, or null when none has been taken.</summary>
    public DateTimeOffset? NewestRestorePoint()
    {
        if (!Directory.Exists(_paths.Backups)) return null;
        return new DirectoryInfo(_paths.Backups).GetDirectories()
            .Where(dir => dir.Name.Length > 0 && char.IsDigit(dir.Name[0]))
            .OrderByDescending(dir => dir.Name)
            .Select(dir => (DateTimeOffset?)new DateTimeOffset(dir.CreationTimeUtc, TimeSpan.Zero))
            .FirstOrDefault();
    }

    /// <summary>
    /// Writes a copy into a folder the person chose, so it survives the loss of this computer. Returns the folder written,
    /// or null when it could not be written.
    /// </summary>
    public string? BackupTo(string folder)
    {
        try
        {
            var target = Path.Combine(folder, $"trex-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
            Directory.CreateDirectory(target);
            if (File.Exists(_paths.Settings)) File.Copy(_paths.Settings, Path.Combine(target, "settings.json"), overwrite: true);
            if (Directory.Exists(_paths.Projects))
            {
                Directory.CreateDirectory(Path.Combine(target, "projects"));
                foreach (var file in Directory.GetFiles(_paths.Projects, "*.json")) File.Copy(file, Path.Combine(target, "projects", Path.GetFileName(file)), overwrite: true);
            }
            var installed = Path.Combine(_paths.Skills, "installed.json");
            if (File.Exists(installed)) File.Copy(installed, Path.Combine(target, "skills-installed.json"), overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Error("backup_to_folder_failed", ex);
            return null;
        }
    }

    private void PruneBackups()
    {
        var old = new DirectoryInfo(_paths.Backups).GetDirectories().Where(dir => char.IsDigit(dir.Name[0])).OrderByDescending(dir => dir.Name).Skip(20);
        foreach (var dir in old) { try { dir.Delete(recursive: true); } catch (IOException) { } }
    }
}
