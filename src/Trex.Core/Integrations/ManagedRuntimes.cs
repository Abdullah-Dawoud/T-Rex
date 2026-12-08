using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Integrations;

public sealed class ManagedInstallException(string message) : Exception(message);

/// <summary>
/// T-Rex's own tool folders under <c>&lt;data root&gt;\runtimes</c>: one Python virtual environment (<c>python-venv</c>) and one npm prefix (<c>tools\npm</c>).
/// Install, Re-check and agent runs all use these exact folders, so a package that installed is a package that is found.
/// The system Python and PATH stay as a fallback for things the user installed by hand.
/// </summary>
public sealed class ManagedRuntimes(IPlatformService platform, ProcessRunner runner)
{
    public static string Root(string dataRoot) => Path.Combine(dataRoot, "runtimes");
    public static string VenvDirectory(string dataRoot) => Path.Combine(Root(dataRoot), "python-venv");
    public static string NpmPrefix(string dataRoot) => Path.Combine(Root(dataRoot), "tools", "npm");
    /// <summary>The folder of one catalog entry's npm packages. npm ci replaces a whole folder, so each entry has its own.</summary>
    public static string NpmPrefix(string dataRoot, string entryId) => Path.Combine(NpmPrefix(dataRoot), entryId);
    /// <summary>Where the pinned requirements file of a pip install is written before pip reads it.</summary>
    public static string PinDirectory(string dataRoot) => Path.Combine(Root(dataRoot), "pins");

    private static string VenvBin(string dataRoot) => Path.Combine(VenvDirectory(dataRoot), OperatingSystem.IsWindows() ? "Scripts" : "bin");
    private static string NpmBin(string prefix) => Path.Combine(prefix, "node_modules", ".bin");

    /// <summary>Folders that hold programs T-Rex installed. They are searched for commands and put first on the PATH of agent runs.</summary>
    public static IReadOnlyList<string> BinDirectories(string dataRoot)
    {
        var list = new List<string> { VenvBin(dataRoot) };
        var npm = NpmPrefix(dataRoot);
        if (Directory.Exists(npm))
            foreach (var entry in Directory.EnumerateDirectories(npm).Order(StringComparer.Ordinal))
                if (!Path.GetFileName(entry).Equals("node_modules", StringComparison.OrdinalIgnoreCase)) list.Add(NpmBin(entry));
        list.Add(NpmBin(npm)); // installs made before 2.6.11 share one prefix
        list.Add(Path.Combine(Root(dataRoot), "tools", "bin"));
        return list;
    }

    /// <summary>The python of T-Rex's environment, or null when it has not been created (or is damaged).</summary>
    public static string? VenvPython(string dataRoot)
    {
        var exe = Path.Combine(VenvBin(dataRoot), OperatingSystem.IsWindows() ? "python.exe" : "python");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>Interpreters to ask, in order: T-Rex's environment first, then the system python.</summary>
    public static IReadOnlyList<(string Path, string Source)> PythonCandidates(IPlatformService platform)
    {
        var list = new List<(string, string)>();
        if (VenvPython(platform.Paths.DataRoot) is { } managed) list.Add((managed, "T-Rex Python environment"));
        foreach (var name in new[] { "python", "python3" })
            if (platform.FindExecutable(name) is { } system && !list.Any(item => string.Equals(item.Item1, system, StringComparison.OrdinalIgnoreCase))) list.Add((system, "system Python"));
        return list;
    }

    /// <summary>What must exist on this computer before the install can start (a command name), or empty.</summary>
    public static string Prerequisite(IntegrationEntry entry) =>
        entry.PipPackage.Length > 0 ? "python" : entry.NpmPackages.Count > 0 ? "npm" : entry.WingetId.Length > 0 ? "winget" : entry.SkillFolders.Count > 0 ? "" : entry.InstallFile;

    /// <summary>Creates the Python environment when it is missing and returns its python. Python 3 on this computer is only used to create it.</summary>
    public async Task<string> EnsureVenvAsync(Action<string> log, CancellationToken token)
    {
        var data = platform.Paths.DataRoot;
        if (VenvPython(data) is { } existing)
        {
            var check = await RunAsync(existing, ["-c", "import sys, pip; print(sys.version.split()[0])"], "venv check", _ => { }, token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            if (check.Succeeded)
            {
                await RequireReportingPipAsync(existing, log, token).ConfigureAwait(false);
                return existing;
            }
            log("T-Rex's Python environment is damaged. Recreating it.");
        }
        var system = platform.FindExecutable("python") ?? (OperatingSystem.IsWindows() ? null : platform.FindExecutable("python3"))
            ?? throw new ManagedInstallException("Python 3 was not found on this computer. Install Python 3.9 or newer once; T-Rex then keeps its own environment.");
        Directory.CreateDirectory(Root(data));
        log("Creating T-Rex's Python environment: " + VenvDirectory(data));
        var created = await RunAsync(system, ["-m", "venv", "--clear", VenvDirectory(data)], "create python environment", log, token, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        if (!created.Succeeded) throw new ManagedInstallException("Could not create the Python environment (exit code " + (created.ExitCode?.ToString() ?? "unknown") + "). " + Tail(created));
        var python = VenvPython(data) ?? throw new ManagedInstallException("The Python environment was created but has no python program inside it.");
        await RequireReportingPipAsync(python, log, token).ConfigureAwait(false);
        return python;
    }

    /// <summary>The oldest pip that writes the install report the hash verification reads.</summary>
    public const string MinimumPip = "22.2";

    /// <summary>
    /// A pinned install is verified from pip's own report of what it wrote, and pip only writes that report from 22.2. The venv keeps
    /// whatever pip its python shipped with (22.0.2 on Ubuntu 22.04), so an install would fail at the last step with pip's usage text
    /// and name neither the version nor the option. The version is checked when the environment is prepared, an upgrade is attempted
    /// when a source is reachable, and otherwise the install stops here with both versions named. It never continues without the
    /// report: the report is what proves the downloaded files are the pinned ones.
    /// </summary>
    private async Task RequireReportingPipAsync(string python, Action<string> log, CancellationToken token)
    {
        var version = await PipVersionAsync(python, token).ConfigureAwait(false);
        if (version is null) throw new ManagedInstallException("T-Rex's Python environment has no working pip, so nothing can be installed into it.");
        if (SupportsReport(version)) return;
        log("T-Rex's Python environment has pip " + version + ", which cannot report what it installed. Trying to reach " + MinimumPip + " or newer.");
        var upgrade = await RunAsync(python, ["-m", "pip", "install", "--disable-pip-version-check", "--no-input", "--upgrade", "pip>=" + MinimumPip],
            "pip upgrade", log, token, TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        var after = await PipVersionAsync(python, token).ConfigureAwait(false);
        if (after is not null && SupportsReport(after)) return;
        throw new ManagedInstallException("pip " + version + " cannot report what it installed; " + MinimumPip + " or newer is needed. "
            + (upgrade.Succeeded ? "The upgrade did not change it." : "T-Rex could not upgrade it on this computer."));
    }

    private async Task<string?> PipVersionAsync(string python, CancellationToken token)
    {
        var result = await RunAsync(python, ["-m", "pip", "--version"], "pip version", _ => { }, token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        if (!result.Succeeded) return null;
        var at = result.Stdout.IndexOf("pip ", StringComparison.Ordinal);
        return at < 0 ? null : result.Stdout[(at + 4)..].Trim().Split(' ')[0];
    }

    /// <summary>True when this pip can write an install report, which is what carries the hash verification.</summary>
    internal static bool SupportsReport(string version) =>
        Version.TryParse(version.Split('+')[0], out var parsed) && parsed >= new Version(22, 2);

    /// <summary>The pip arguments of a pinned install. pip refuses any requirement without an exact version and any file whose SHA-256 is not listed.</summary>
    public static IReadOnlyList<string> PipArguments(string requirementsFile, string reportFile) =>
        ["-m", "pip", "install", "--disable-pip-version-check", "--no-input", "--ignore-installed", "--require-hashes", "--no-deps", "--report", reportFile, "-r", requirementsFile];

    /// <summary>The npm arguments of a pinned install: exactly the lock file, with no install scripts.</summary>
    public static IReadOnlyList<string> NpmArguments(string prefix) => ["ci", "--prefix", prefix, "--ignore-scripts", "--no-audit", "--no-fund", "--loglevel=error"];

    /// <summary>
    /// Installs a hashed requirements file into T-Rex's Python environment, then checks pip's own report: every file pip installed must be one whose
    /// SHA-256 the requirements list. Returns the requirements text as read back from disk after the install.
    /// </summary>
    public async Task<string> PipInstallAsync(string entryId, string requirements, Action<string> log, CancellationToken token)
    {
        var pinned = IntegrationPins.PipRequirements(requirements);
        if (pinned.Count == 0 || pinned.Any(item => item.Hashes.Count == 0))
            throw new ManagedInstallException("Not installed: the requirements are not pinned with SHA-256 hashes.");
        var python = await EnsureVenvAsync(log, token).ConfigureAwait(false);
        var folder = PinDirectory(platform.Paths.DataRoot);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, entryId + ".requirements.txt");
        var report = Path.Combine(folder, entryId + ".pip-report.json");
        File.WriteAllText(file, requirements);
        File.Delete(report);
        log("Running: python -m pip install --require-hashes -r " + file + "  (T-Rex Python environment)");
        var result = await RunAsync(python, PipArguments(file, report), "pip install " + entryId, log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
        if (!result.Succeeded) throw new ManagedInstallException("pip failed (exit code " + (result.ExitCode?.ToString() ?? "unknown") + "). " + Tail(result));
        var used = IntegrationPins.Normalize(File.ReadAllText(file));
        VerifyPipReport(IntegrationPins.PipRequirements(used), File.Exists(report) ? File.ReadAllText(report) : "");
        log("Verified: every downloaded file matches a SHA-256 in the pinned requirements.");
        return used;
    }

    /// <summary>Each item pip installed must be a pinned requirement, and the hash of the file it used must be one the requirements list.</summary>
    public static void VerifyPipReport(IReadOnlyList<IntegrationPins.PipRequirement> pinned, string reportJson)
    {
        if (reportJson.Length == 0) throw new ManagedInstallException("pip wrote no install report, so the downloaded files cannot be checked.");
        using var report = System.Text.Json.JsonDocument.Parse(reportJson);
        if (!report.RootElement.TryGetProperty("install", out var items)) throw new ManagedInstallException("pip's install report lists nothing.");
        foreach (var item in items.EnumerateArray())
        {
            var name = IntegrationPins.NormalizeName(item.GetProperty("metadata").GetProperty("name").GetString() ?? "");
            var hash = item.TryGetProperty("download_info", out var info) && info.TryGetProperty("archive_info", out var archive)
                && archive.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("sha256", out var sha) ? sha.GetString()?.ToLowerInvariant() ?? "" : "";
            var allowed = pinned.Where(requirement => requirement.Name == name).SelectMany(requirement => requirement.Hashes).ToHashSet();
            if (allowed.Count == 0) throw new ManagedInstallException("pip installed " + name + ", which is not in the pinned requirements.");
            if (hash.Length == 0 || !allowed.Contains(hash)) throw new ManagedInstallException("The file pip installed for " + name + " does not match a pinned SHA-256.");
        }
    }

    /// <summary>
    /// Installs one entry's pinned package.json and package-lock.json into its own folder with npm ci and no install scripts, then checks npm's
    /// record of what it installed against the lock. Returns the package.json and lock text as read back from disk.
    /// </summary>
    public async Task<(string Manifest, string Lock)> NpmInstallAsync(string entryId, string manifest, string lockJson, Action<string> log, CancellationToken token)
    {
        var npm = platform.FindExecutable("npm") ?? throw new ManagedInstallException("npm was not found. Install Node.js once (nodejs.org); T-Rex then keeps its own tools folder.");
        var prefix = NpmPrefix(platform.Paths.DataRoot, entryId);
        Directory.CreateDirectory(prefix);
        File.WriteAllText(Path.Combine(prefix, "package.json"), manifest);
        File.WriteAllText(Path.Combine(prefix, "package-lock.json"), lockJson);
        log("Running: npm ci --ignore-scripts  (" + prefix + ")");
        var result = await RunAsync(npm, NpmArguments(prefix), "npm ci " + entryId, log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
        if (!result.Succeeded) throw new ManagedInstallException("npm failed (exit code " + (result.ExitCode?.ToString() ?? "unknown") + "). " + Tail(result));
        var usedManifest = IntegrationPins.Normalize(File.ReadAllText(Path.Combine(prefix, "package.json")));
        var usedLock = IntegrationPins.Normalize(File.ReadAllText(Path.Combine(prefix, "package-lock.json")));
        var installed = Path.Combine(prefix, "node_modules", ".package-lock.json");
        VerifyNpmInstall(IntegrationPins.NpmLockPackages(usedLock), File.Exists(installed) ? File.ReadAllText(installed) : "");
        log("Verified: every installed package matches the integrity hash in the pinned lock file.");
        return (usedManifest, usedLock);
    }

    /// <summary>Every package npm installed must be in the pinned lock with the same version and integrity hash.</summary>
    public static void VerifyNpmInstall(IReadOnlyDictionary<string, IntegrationPins.NpmLockPackage> pinned, string installedLockJson)
    {
        if (installedLockJson.Length == 0) throw new ManagedInstallException("npm left no record of what it installed, so the packages cannot be checked.");
        var installed = IntegrationPins.NpmLockPackages(installedLockJson);
        if (installed.Count == 0) throw new ManagedInstallException("npm installed no packages.");
        foreach (var (path, package) in installed)
        {
            if (!pinned.TryGetValue(path, out var expected)) throw new ManagedInstallException("npm installed " + path + ", which is not in the pinned lock file.");
            if (expected.Version != package.Version || expected.Integrity.Length == 0
                || (package.Integrity.Length > 0 && !string.Equals(expected.Integrity, package.Integrity, StringComparison.Ordinal)))
                throw new ManagedInstallException("The package npm installed at " + path + " does not match the pinned lock file.");
        }
    }

    public async Task WingetInstallAsync(string id, string version, Action<string> log, CancellationToken token)
    {
        var winget = platform.FindExecutable("winget") ?? throw new ManagedInstallException("winget was not found. Install \"App Installer\" from the Microsoft Store, or use the project's own download page.");
        if (version.Length == 0) throw new ManagedInstallException("Not installed: " + id + " has no exact version.");
        log("Running: winget install --id " + id + " --version " + version + " --exact");
        var result = await RunAsync(winget, ["install", "--id", id, "--version", version, "-e", "--accept-source-agreements", "--accept-package-agreements"], "winget install " + id, log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
        // winget reports "already installed, no newer version" with a non-zero code; the verification step decides whether the program is really there.
        if (!result.Succeeded && !(result.Stdout + result.Stderr).Contains("already installed", StringComparison.OrdinalIgnoreCase))
            throw new ManagedInstallException("winget failed (exit code " + (result.ExitCode?.ToString() ?? "unknown") + "). " + Tail(result));
        if (platform is PlatformServiceBase local) local.RefreshSearchPath();
    }

    private async Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> arguments, string label, Action<string> log, CancellationToken token, TimeSpan timeout)
    {
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = file, Arguments = arguments, WorkingDirectory = platform.Paths.DataRoot, Label = label, Timeout = timeout,
            Environment = platform.ChildEnvironment(), OnStdoutLine = log, OnStderrLine = log,
        }, token).ConfigureAwait(false);
        if (result.Outcome == ProcessOutcome.Cancelled) throw new OperationCanceledException(token);
        return result;
    }

    private static string Tail(ProcessResult result)
    {
        var lines = (result.Stderr + "\n" + result.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.TakeLast(3));
    }
}
