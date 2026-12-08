using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Core.Integrations;

public enum IntegrationStatus { Available, Installed, Installing, Unavailable, Failed }

public sealed record IntegrationView(IntegrationEntry Entry, IntegrationStatus Status, string Detail, string? RecommendedReason);

/// <summary>Remembers what the user did with a library entry. Only the user's own choices are stored.</summary>
public sealed class IntegrationState
{
    /// <summary>The user installed it (by T-Rex or by following the project's own steps) and told T-Rex.</summary>
    public bool Installed { get; set; }
    /// <summary>The user declined recommendations for this entry. It stays in the library.</summary>
    public bool Declined { get; set; }
    public DateTimeOffset? InstalledAt { get; set; }
}

/// <summary>The outcome of an install. <see cref="ContentHash"/> is set only when T-Rex verified what it downloaded against the entry's pins.</summary>
public sealed record IntegrationResult(bool Succeeded, string Message, string Log = "", string ContentHash = "", bool AlreadyPresent = false);

/// <summary>
/// Install, detect and recommend library entries. Nothing runs without an explicit call from a button.
/// One install per entry at a time; a command install can be cancelled; the command is fixed in the catalog,
/// never assembled from web content; and Guided entries only open the project's official page.
/// </summary>
public sealed class IntegrationManager(IPlatformService platform, ProcessRunner runner, Func<TrexSettings> currentSettings, Action saveSettings, Func<Trex.Core.Skills.SkillManager?>? skills = null)
{
    private readonly ManagedRuntimes _managed = new(platform, runner);
    private TrexSettings settings => currentSettings();
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every installation started from Tools, live and finished. The cards and the Downloads page both read it.</summary>
    public InstallJobs Jobs { get; } = new();
    private readonly object _gate = new();

    public IReadOnlyList<IntegrationView> Views(string? teamId = null) =>
        IntegrationCatalog.All.Select(entry => View(entry, teamId)).ToList();

    public IntegrationView View(IntegrationEntry entry, string? teamId = null)
    {
        bool running; lock (_gate) running = _running.Contains(entry.Id);
        var state = settings.Integrations.GetValueOrDefault(entry.Id);
        string? reason = teamId is not null && entry.TeamReasons.TryGetValue(teamId, out var text) ? text : null;
        var job = Jobs.Get(entry.Id);
        if (running || job is { Active: true }) return new(entry, IntegrationStatus.Installing, job?.Message is { Length: > 0 } live ? live : "Installing...", reason);
        if (Detected(entry) is { } found) return new(entry, IntegrationStatus.Installed, "Found on this computer: " + found, reason);
        // A project T-Rex can check is installed only when the check says so. "I installed it" counts only for projects with no possible check.
        if (state?.Installed == true && !entry.Probeable) return new(entry, IntegrationStatus.Installed, "Marked as installed by you", reason);
        if (job is { State: InstallJobState.Failed }) return new(entry, IntegrationStatus.Failed, job.Message, reason);
        if (entry.Install == IntegrationInstall.Command && ManagedRuntimes.Prerequisite(entry) is { Length: > 0 } needed && platform.FindExecutable(needed) is null
            && !(needed == "python" && ManagedRuntimes.VenvPython(platform.Paths.DataRoot) is not null))
            return new(entry, IntegrationStatus.Unavailable, $"Needs {needed} on this computer first", reason);
        return new(entry, IntegrationStatus.Available, "Not installed", reason);
    }

    /// <summary>
    /// Entries worth suggesting to a team: they list the team and were not declined. A suggestion stays in the list while it installs,
    /// after a failed install (so it can be retried) and after an install finished in this session (shown as Installed).
    /// </summary>
    public IReadOnlyList<IntegrationView> RecommendedFor(string teamId) => IntegrationCatalog.All
        .Where(entry => entry.TeamReasons.ContainsKey(teamId) && settings.Integrations.GetValueOrDefault(entry.Id)?.Declined != true)
        .Select(entry => View(entry, teamId))
        .Where(view => view.Status is IntegrationStatus.Available or IntegrationStatus.Unavailable or IntegrationStatus.Installing or IntegrationStatus.Failed
            || view.Status == IntegrationStatus.Installed && Jobs.Get(view.Entry.Id) is { State: InstallJobState.Succeeded })
        .ToList();

    public void Decline(string id) { State(id).Declined = true; saveSettings(); }
    public void Undecline(string id) { State(id).Declined = false; saveSettings(); }

    public void MarkInstalled(string id)
    {
        var state = State(id); state.Installed = true; state.InstalledAt ??= DateTimeOffset.UtcNow; state.Declined = false; saveSettings();
    }

    /// <summary>Stops tracking the entry. It never deletes a program the user installed by hand.</summary>
    public void Forget(string id) { settings.Integrations.Remove(id); saveSettings(); }

    private string? Detected(IntegrationEntry entry) => IntegrationProbe.Peek(platform, entry);

    private IntegrationState State(string id) => settings.Integrations.TryGetValue(id, out var state) ? state : settings.Integrations[id] = new IntegrationState();

    /// <summary>Checks every Python-based library project once, off the UI thread, so the first list that opens already shows the right state.</summary>
    public void WarmUp()
    {
        foreach (var entry in IntegrationCatalog.All.Where(entry => entry.PythonModule.Length > 0))
            IntegrationProbe.PythonModule(platform, entry.PythonModule);
    }

    /// <summary>Forgets cached answers and checks one project again now. Run it off the UI thread.</summary>
    public string? Recheck(IntegrationEntry entry)
    {
        IntegrationProbe.Invalidate();
        if (platform is Trex.Core.Platform.PlatformServiceBase local) local.RefreshSearchPath();
        return IntegrationProbe.Detect(platform, entry);
    }

    /// <summary>Cancels a running installation. The job ends as Cancelled and the process tree is stopped.</summary>
    public bool CancelInstall(string id) => Jobs.Cancel(id);

    public async Task<IntegrationResult> InstallAsync(IntegrationEntry entry, Action<string>? progress, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? expectedSkillHashes = null)
    {
        if (entry.Install != IntegrationInstall.Command) return new(false, "This project is installed with its own official steps. Open its page from the library.");
        // Nothing is installed by bare name or from a moving branch: every managed entry must carry exact, hashed pins.
        if (IntegrationPins.Problem(entry) is { } unpinned) return new(false, "Not installed. " + unpinned);
        // The job exists before anything else happens, so every screen can show "Installing" at once.
        var command = entry.InstallCommandText;
        var job = Jobs.Start(entry.Id, entry.Name, command);
        if (job is null) return new(false, entry.Name + " is already installing.");
        lock (_gate) _running.Add(entry.Id);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, job.Cancellation.Token);
        IntegrationResult Done(IntegrationResult result, InstallJobState state)
        {
            Jobs.Finish(job, state, result.Message);
            return result;
        }
        void Log(string line) { Jobs.Append(job, line); progress?.Invoke(line); }
        try
        {
            if (entry.SkillFolders.Count == 0 && await Task.Run(() => IntegrationProbe.Detect(platform, entry), CancellationToken.None).ConfigureAwait(false) is not null)
            { LinkMcp(entry, Log); MarkInstalled(entry.Id); return Done(new(true, entry.Name + " is already installed.", AlreadyPresent: true), InstallJobState.Succeeded); }
            var log = "";
            var contentHash = "";
            if (entry.Managed) contentHash = await InstallManagedAsync(entry, Log, linked.Token, expectedSkillHashes).ConfigureAwait(false);
            else
            {
                var file = platform.FindExecutable(entry.InstallFile);
                if (file is null) return Done(new(false, $"{entry.InstallFile} was not found on this computer. Install it first, then try again."), InstallJobState.Failed);
                Log("Running: " + command);
                var result = await runner.RunAsync(new ProcessRequest
                {
                    FileName = file, Arguments = entry.InstallArguments, WorkingDirectory = platform.Paths.DataRoot, Label = "install " + entry.Id,
                    Timeout = TimeSpan.FromMinutes(10), Environment = platform.ChildEnvironment(),
                    OnStdoutLine = Log, OnStderrLine = Log,
                }, linked.Token).ConfigureAwait(false);
                log = (result.Stdout + "\n" + result.Stderr).Trim();
                if (result.Outcome == ProcessOutcome.Cancelled)
                    return Done(new(false, "Installation cancelled. Nothing was changed by T-Rex beyond what the installer had already done.", log), InstallJobState.Cancelled);
                if (!result.Succeeded)
                    return Done(new(false, $"Installation failed (exit code {result.ExitCode?.ToString() ?? "unknown"}). See the log.", log), InstallJobState.Failed);
            }
            // Verification loop: the very same probe that Re-check and the Team view use. "Installed" is never claimed before it passes.
            Log("Checking that " + entry.Name + " can be found...");
            IntegrationProbe.Invalidate();
            if (platform is PlatformServiceBase local) local.RefreshSearchPath();
            var verified = entry.Probeable ? await Task.Run(() => IntegrationProbe.Detect(platform, entry), CancellationToken.None).ConfigureAwait(false) : "not checkable";
            if (verified is null)
            {
                var why = IntegrationProbe.Diagnose(platform, entry);
                Log("Check failed. " + why);
                return Done(new(false, entry.Name + " finished installing but T-Rex cannot find it. " + why, log), InstallJobState.Failed);
            }
            Log("Found: " + verified);
            LinkMcp(entry, Log);
            MarkInstalled(entry.Id);
            return Done(new(true, entry.Name + " is installed and verified (" + verified + ").", log, contentHash), InstallJobState.Succeeded);
        }
        catch (ManagedInstallException ex)
        {
            Log(ex.Message);
            return Done(new(false, ex.Message), InstallJobState.Failed);
        }
        catch (Trex.Core.Skills.SkillException ex)
        {
            Log(ex.Message);
            return Done(new(false, "Could not install the skills: " + ex.Message), InstallJobState.Failed);
        }
        catch (OperationCanceledException)
        {
            return Done(new(false, "Installation cancelled."), InstallJobState.Cancelled);
        }
        finally
        {
            lock (_gate) _running.Remove(entry.Id);
            IntegrationProbe.Invalidate();
        }
    }

    /// <summary>
    /// Installs a program that is not a library project (FFmpeg) with winget, as a visible install job, and checks it with the same probe the Team view uses.
    /// The job id is "program:" + program id.
    /// </summary>
    public async Task<IntegrationResult> InstallProgramAsync(string programId, string name, string wingetId, string wingetVersion, Func<string?> detect, CancellationToken cancellationToken)
    {
        var jobId = "program:" + programId;
        var job = Jobs.Start(jobId, name, "winget install --id " + wingetId + " --version " + wingetVersion + " --exact");
        if (job is null) return new(false, name + " is already installing.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, job.Cancellation.Token);
        IntegrationResult Done(IntegrationResult result, InstallJobState state) { Jobs.Finish(job, state, result.Message); return result; }
        void Log(string line) => Jobs.Append(job, line);
        try
        {
            if (await Task.Run(detect).ConfigureAwait(false) is { } present) return Done(new(true, name + " is already installed (" + present + ")."), InstallJobState.Succeeded);
            await _managed.WingetInstallAsync(wingetId, wingetVersion, Log, linked.Token).ConfigureAwait(false);
            if (platform is PlatformServiceBase local) local.RefreshSearchPath();
            Log("Checking that " + name + " can be found...");
            var found = await Task.Run(detect).ConfigureAwait(false);
            if (found is null)
                return Done(new(false, name + " finished installing but T-Rex cannot find it. Open a new window or use Locate executable to point T-Rex at it."), InstallJobState.Failed);
            Log("Found: " + found);
            return Done(new(true, name + " is installed and verified (" + found + ")."), InstallJobState.Succeeded);
        }
        catch (ManagedInstallException ex) { Log(ex.Message); return Done(new(false, ex.Message), InstallJobState.Failed); }
        catch (OperationCanceledException) { return Done(new(false, "Installation cancelled."), InstallJobState.Cancelled); }
    }

    /// <summary>The id of the entry in T-Rex's own MCP list.</summary>
    public static string McpId(IntegrationEntry entry) => "mcp-" + entry.Id;

    /// <summary>
    /// Adds an installed MCP server to T-Rex's MCP list (asks before each use), so agents can use it without manual wiring.
    /// Does nothing when the entry is not an MCP server, is already linked, or has no command T-Rex can start.
    /// </summary>
    public bool LinkMcp(IntegrationEntry entry, Action<string>? log = null)
    {
        if (!entry.IsMcpServer || skills?.Invoke() is not { } manager) return false;
        if (manager.Installed().Any(skill => skill.Id == McpId(entry))) { log?.Invoke("Already in T-Rex's connected tools."); return true; }
        if (entry.Executable.Length == 0 || platform.FindExecutable(entry.Executable) is not { } program) return false;
        manager.AddMcpServer(entry.Name, program, entry.McpArguments, new Dictionary<string, string>(), McpId(entry),
            $"Installed and linked by T-Rex from {entry.Repository}. T-Rex asks before each use.");
        IntegrationProbe.Invalidate();
        log?.Invoke("Added to T-Rex's connected tools: " + entry.Name + " (asks before each use).");
        return true;
    }

    /// <summary>Runs the pinned install and returns the hash of the content T-Rex verified, or "" when there is nothing to verify.</summary>
    private async Task<string> InstallManagedAsync(IntegrationEntry entry, Action<string> log, CancellationToken token, IReadOnlyDictionary<string, string>? expectedSkillHashes)
    {
        if (entry.PipPackage.Length > 0)
        {
            var used = await _managed.PipInstallAsync(entry.Id, entry.PipRequirements, log, token).ConfigureAwait(false);
            return IntegrationPins.DefinitionHash(entry, used, "", "");
        }
        if (entry.NpmPackages.Count > 0)
        {
            var (manifest, npmLock) = await _managed.NpmInstallAsync(entry.Id, entry.NpmManifest, entry.NpmLock, log, token).ConfigureAwait(false);
            return IntegrationPins.DefinitionHash(entry, "", manifest, npmLock);
        }
        if (entry.WingetId.Length > 0)
        {
            // winget checks the installer against the SHA-256 in the manifest of that exact version.
            await _managed.WingetInstallAsync(entry.WingetId, entry.WingetVersion, log, token).ConfigureAwait(false);
            return IntegrationPins.DefinitionHash(entry);
        }
        if (entry.SkillFolders.Count > 0) return await InstallSkillsAsync(entry, log, token, expectedSkillHashes).ConfigureAwait(false);
        return "";
    }

    /// <summary>
    /// Downloads each skill folder at the pinned commit without registering it and hashes the files. Folders without SKILL.md are left out.
    /// The returned hashes are what <see cref="InstallAsync"/> compares the real download against.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> StageSkillsAsync(IntegrationEntry entry, CancellationToken token)
    {
        if (IntegrationPins.Problem(entry) is { } unpinned) throw new ManagedInstallException(unpinned);
        var manager = skills?.Invoke() ?? throw new ManagedInstallException("The skills manager is not available.");
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in entry.SkillFolders)
        {
            Trex.Core.Skills.GitHubStagedSkill? staged = null;
            try
            {
                await manager.AddFromGitHubAsync($"https://github.com/{entry.Repository}/tree/{entry.SkillRef}/{folder}", null, token,
                    gate: (found, _) => { staged = found; return Task.FromResult(false); }).ConfigureAwait(false);
            }
            catch (Trex.Core.Skills.SkillException) when (staged is not null) { }
            catch (Trex.Core.Skills.SkillException ex) when (ex.Message.Contains("no SKILL.md", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (staged is null) throw new ManagedInstallException("Could not download " + folder + " at commit " + entry.SkillRef + ".");
            if (!staged.Commit.Equals(entry.SkillRef, StringComparison.OrdinalIgnoreCase)) throw new ManagedInstallException(folder + " resolved to a different commit than the pin.");
            hashes[folder.Trim('/')] = staged.ContentHash;
        }
        return hashes;
    }

    /// <summary>The content hash of a set of staged skill folders, tied to the entry's pin.</summary>
    public static string SkillsContentHash(IntegrationEntry entry, IReadOnlyDictionary<string, string> folderHashes) =>
        IntegrationPins.Hash(IntegrationPins.DefinitionHash(entry) + "\n" + string.Join("\n", folderHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + ":" + pair.Value)));

    private async Task<string> InstallSkillsAsync(IntegrationEntry entry, Action<string> log, CancellationToken token, IReadOnlyDictionary<string, string>? expected)
    {
        var manager = skills?.Invoke() ?? throw new ManagedInstallException("The skills manager is not available.");
        var registered = manager.Installed().Select(skill => skill.Manifest.Source).Where(source => source is not null && source.Repository.Equals(entry.Repository, StringComparison.OrdinalIgnoreCase))
            .Select(source => source!.BasePath.Trim('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var folder in entry.SkillFolders)
        {
            token.ThrowIfCancellationRequested();
            var key = folder.Trim('/');
            if (registered.Contains(key)) { log("Already registered: " + folder); if (expected?.TryGetValue(key, out var known) == true) seen[key] = known; continue; }
            log("Downloading skill: " + folder + " at commit " + entry.SkillRef);
            var mismatch = "";
            try
            {
                var installed = await manager.AddFromGitHubAsync($"https://github.com/{entry.Repository}/tree/{entry.SkillRef}/{folder}",
                    new Progress<Trex.Core.Skills.InstallProgress>(item => log(item.Step)), token, gate: (staged, _) =>
                    {
                        // The files registered must be the files that were verified: same commit, same content hash.
                        if (!staged.Commit.Equals(entry.SkillRef, StringComparison.OrdinalIgnoreCase)) mismatch = "resolved to a different commit than the pin";
                        else if (expected is not null && (!expected.TryGetValue(key, out var hash) || !hash.Equals(staged.ContentHash, StringComparison.OrdinalIgnoreCase)))
                            mismatch = "no longer matches the hash that was verified";
                        seen[key] = staged.ContentHash;
                        return Task.FromResult(mismatch.Length == 0);
                    }).ConfigureAwait(false);
                log("Registered skill: " + installed.Manifest.Name);
            }
            catch (Trex.Core.Skills.SkillException) when (mismatch.Length > 0) { throw new ManagedInstallException("Not installed: " + folder + " " + mismatch + "."); }
            // A folder without SKILL.md is not a skill. It is skipped, never counted as a failure or as missing.
            catch (Trex.Core.Skills.SkillException ex) when (ex.Message.Contains("no SKILL.md", StringComparison.OrdinalIgnoreCase)) { log("Skipped (not a skill): " + folder); }
        }
        return SkillsContentHash(entry, seen);
    }

    /// <summary>
    /// What <see cref="UninstallAsync"/> removes for an entry, so the user can confirm first: the installed skills it deletes (each
    /// skill's folder goes with it), the names of the keys saved for those skills that are deleted, and the package it removes.
    /// Key values are never read into the plan; only whether a key is saved.
    /// </summary>
    public IntegrationRemovalPlan RemovalPlan(IntegrationEntry entry)
    {
        var installed = skills?.Invoke()?.Installed() ?? [];
        var affected = installed.Where(skill => entry.SkillFolders.Count > 0
            ? skill.Manifest.Source is { } source && source.Repository.Equals(entry.Repository, StringComparison.OrdinalIgnoreCase)
                && entry.SkillFolders.Contains(source.BasePath.Trim('/'), StringComparer.OrdinalIgnoreCase)
            : entry.IsMcpServer && skill.Id == McpId(entry)).ToList();
        var keys = affected.SelectMany(skill => (skill.Manifest.Mcp?.SecretEnv ?? [])
                .Where(name => !string.IsNullOrEmpty(platform.SecureStore.Get(Trex.Core.Skills.SkillManager.SecretKey(skill.Id, name))))
                .Select(name => skill.Manifest.Name + " · " + name))
            .ToList();
        var package = entry.SkillFolders.Count > 0 ? ""
            : entry.PipPackage.Length > 0 ? "the Python package " + entry.PipPackage
            : entry.NpmPackages.Count > 0 ? "the npm packages T-Rex installed for it"
            : "the program installed for it";
        return new(affected.Select(skill => skill.Manifest.Name).ToList(), keys, package);
    }

    public async Task<IntegrationResult> UninstallAsync(IntegrationEntry entry, CancellationToken cancellationToken)
    {
        if (!entry.CanUninstall) { Forget(entry.Id); return new(true, "Stopped tracking " + entry.Name + ". T-Rex did not install it, so it was not removed."); }
        lock (_gate) if (!_running.Add(entry.Id)) return new(false, entry.Name + " is busy.");
        try
        {
            string? file; IReadOnlyList<string> arguments;
            if (entry.SkillFolders.Count > 0)
            {
                var manager = skills?.Invoke();
                if (manager is null) return new(false, "The skills manager is not available.");
                foreach (var skill in manager.Installed().Where(skill => skill.Manifest.Source is { } source && source.Repository.Equals(entry.Repository, StringComparison.OrdinalIgnoreCase)
                    && entry.SkillFolders.Contains(source.BasePath.Trim('/'), StringComparer.OrdinalIgnoreCase)).ToList())
                    manager.Remove(skill.Id);
                Forget(entry.Id); IntegrationProbe.Invalidate();
                return new(true, entry.Name + " skills were removed.");
            }
            if (entry.IsMcpServer && skills?.Invoke() is { } mcpManager && mcpManager.Installed().Any(skill => skill.Id == McpId(entry))) mcpManager.Remove(McpId(entry));
            if (entry.PipPackage.Length > 0)
            {
                file = ManagedRuntimes.VenvPython(platform.Paths.DataRoot);
                if (file is null) { Forget(entry.Id); IntegrationProbe.Invalidate(); return new(true, "T-Rex's Python environment does not exist, so there is nothing to remove."); }
                arguments = ["-m", "pip", "uninstall", "-y", entry.PipPackage];
            }
            else if (entry.NpmPackages.Count > 0 && Directory.Exists(ManagedRuntimes.NpmPrefix(platform.Paths.DataRoot, entry.Id)))
            {
                // A pinned install owns its whole folder: removing the folder removes exactly what npm ci put there.
                Directory.Delete(ManagedRuntimes.NpmPrefix(platform.Paths.DataRoot, entry.Id), recursive: true);
                Forget(entry.Id); IntegrationProbe.Invalidate();
                return new(true, entry.Name + " was removed.");
            }
            else if (entry.NpmPackages.Count > 0)
            {
                file = platform.FindExecutable("npm");
                arguments = ["uninstall", "--prefix", ManagedRuntimes.NpmPrefix(platform.Paths.DataRoot), .. entry.NpmPackages];
            }
            else { file = platform.FindExecutable(entry.UninstallFile) ?? entry.UninstallFile; arguments = entry.UninstallArguments; }
            if (file is null) return new(false, "The program needed to remove " + entry.Name + " was not found.");
            var result = await runner.RunAsync(new ProcessRequest { FileName = file, Arguments = arguments, WorkingDirectory = platform.Paths.DataRoot,
                Label = "uninstall " + entry.Id, Timeout = TimeSpan.FromMinutes(5), Environment = platform.ChildEnvironment() }, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded) return new(false, "Removal failed. See the log.", (result.Stdout + "\n" + result.Stderr).Trim());
            Forget(entry.Id); IntegrationProbe.Invalidate();
            return new(true, entry.Name + " was removed.");
        }
        finally { lock (_gate) _running.Remove(entry.Id); }
    }
}

/// <summary>What uninstalling an integration removes: skills, saved key names (never values) and the package.</summary>
public sealed record IntegrationRemovalPlan(IReadOnlyList<string> Skills, IReadOnlyList<string> Keys, string Package)
{
    /// <summary>The confirmation text, naming everything that will be deleted.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (Package.Length > 0) parts.Add($"This removes {Package}.");
        if (Skills.Count > 0) parts.Add("These skills and their folders are deleted: " + string.Join(", ", Skills) + ".");
        parts.Add(Keys.Count > 0 ? "These saved keys are deleted and cannot be recovered: " + string.Join(", ", Keys) + "." : "No saved keys are deleted.");
        return string.Join(" ", parts);
    }
}
