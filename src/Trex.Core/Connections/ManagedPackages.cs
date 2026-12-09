using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Downloads;

namespace Trex.Core.Connections;

/// <summary>How a reviewed MCP server is started once T-Rex has installed it.</summary>
public sealed record ManagedLaunch(string Command, IReadOnlyList<string> Arguments);

/// <summary>An MCP package installed by T-Rex: the pinned version and how to start it.</summary>
public sealed record ManagedInstall(string SkillId, string Kind, string Package, string Version, string Command, IReadOnlyList<string> Arguments, DateTimeOffset InstalledAt)
{
    /// <summary>SHA-256 of <see cref="Command"/> recorded when T-Rex installed it. Empty for records written by older versions.</summary>
    public string CommandSha256 { get; init; } = "";
    /// <summary>
    /// SHA-256 of the installed Python distribution's RECORD file (its list of files with their hashes), recorded at install. Empty for npm
    /// installs and for records written by older versions.
    /// </summary>
    public string PackageRecordSha256 { get; init; } = "";
    /// <summary>The interpreter T-Rex's private environment actually used, e.g. "3.13.18". Empty for npm installs and for older records.</summary>
    public string PythonVersion { get; init; } = "";
}

/// <summary>The pinned package behind an npx or uvx command line from the reviewed catalog.</summary>
public sealed record PackageRef(string Kind, string Name, string Version, string Executable, IReadOnlyList<string> RestArguments)
{
    /// <summary>
    /// The exact thing to hand the installer when it is more than name==version: an extra such as "graphifyy[mcp]", pinned by the entry that asks for
    /// the install. The installer reads the spec it is given and knows no package names of its own; a name in an if-statement is what grew the
    /// graphifyy carve-out in the first place.
    /// </summary>
    public string InstallSpec { get; init; } = "";

    /// <summary>The Python range this entry needs. Empty takes the managed default; an entry may narrow or widen it.</summary>
    public string Python { get; init; } = "";

    /// <summary>Programs the package must leave in the environment besides <see cref="Executable"/>, such as an extra's second console script.</summary>
    public IReadOnlyList<string> RequiredScripts { get; init; } = [];

    public string Spec => InstallSpec.Length > 0 ? InstallSpec : Kind == "npm" ? $"{Name}@{Version}" : $"{Name}=={Version}";

    public string PythonSpec => Python.Length > 0 ? Python : ManagedPythonLock.PythonSpec;

    /// <summary>Reads "npx -y @scope/name@1.2.3 --flag" or "uvx [--from pkg==1.2.3 cmd | pkg==1.2.3] args". Null when it is not a pinned package.</summary>
    public static PackageRef? Parse(string command, IReadOnlyList<string> args)
    {
        var tool = Path.GetFileNameWithoutExtension(command).ToLowerInvariant();
        if (tool == "npx")
        {
            var rest = args.SkipWhile(arg => arg is "-y" or "--yes").ToList();
            if (rest.Count == 0) return null;
            var spec = rest[0];
            var at = spec.LastIndexOf('@');
            if (at <= 0) return null; // unpinned or a bare scope
            var name = spec[..at];
            var version = spec[(at + 1)..];
            if (!IsVersion(version) || !IsNpmName(name)) return null;
            return new PackageRef("npm", name, version, "", rest.Skip(1).ToList());
        }
        if (tool == "uvx")
        {
            var list = args.ToList();
            string spec, executable;
            List<string> rest;
            if (list.Count >= 3 && list[0] == "--from") { spec = list[1]; executable = list[2]; rest = list.Skip(3).ToList(); }
            else if (list.Count >= 1) { spec = list[0]; executable = ""; rest = list.Skip(1).ToList(); }
            else return null;
            var parts = spec.Split("==");
            if (parts.Length != 2 || !IsVersion(parts[1]) || !IsPythonName(parts[0]) || executable.Length > 0 && !IsPythonName(executable)) return null;
            return new PackageRef("pypi", parts[0], parts[1], executable.Length > 0 ? executable : parts[0], rest);
        }
        return null;
    }

    private static bool IsVersion(string value) => value.Length is > 0 and <= 128 && char.IsAsciiDigit(value[0])
        && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '+');
    private static bool IsNpmName(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, @"^(@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$");
    private static bool IsPythonName(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9][A-Za-z0-9._-]*$");
}

/// <summary>
/// Installs reviewed MCP packages into T-Rex's own folder (one folder per skill
/// and version): npm packages with npm, PyPI packages into their own virtual
/// environment with uv. Each install happens in a staging folder that replaces
/// the old version only when it succeeded, so a failure leaves the previous
/// version (or nothing) behind. npm and uv verify package integrity themselves.
/// </summary>
public sealed class ManagedPackages(IPlatformService platform, ProcessRunner runner, TrexLog? log = null, DownloadManager? downloadManager = null)
{
    public string Root => Path.Combine(platform.Paths.DataRoot, "tools");

    private string RecordPath(string skillId) => Path.Combine(Location(skillId), "installed.json");
    public bool HasInstallRecord(string skillId) => File.Exists(RecordPath(skillId));

    public ManagedInstall? Installed(string skillId)
    {
        try
        {
            if (Json.ReadFile<ManagedInstall>(RecordPath(skillId)) is not { } record || !File.Exists(record.Command)) return null;
            // npm launches through a shared Node executable. Its presence alone
            // says nothing about whether the installed server still exists.
            if (record.Kind == "npm" && (record.Arguments.Count == 0 || !Path.IsPathFullyQualified(record.Arguments[0])
                || !File.Exists(record.Arguments[0]))) return null;
            return record;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The install, checked before T-Rex runs it: the launcher must still match <see cref="ManagedInstall.CommandSha256"/>, and for a Python
    /// package its RECORD must match <see cref="ManagedInstall.PackageRecordSha256"/> and every file the RECORD lists (the package's modules and
    /// its launchers) must still match the hash in it, so a changed imported module is caught, not only a changed launcher. A changed install
    /// is refused with <paramref name="problem"/> and is never reinstalled silently. A record from an older version without these hashes gets
    /// them recorded now from the files as they are.
    /// </summary>
    public ManagedInstall? VerifiedInstall(string skillId, out string? problem)
    {
        problem = null;
        if (Installed(skillId) is not { } install) return null;
        // npm packages start through the shared Node executable, which updates on its own; their check stays as it was.
        if (install.Kind != "pypi") return install;
        var command = Trex.Core.Connections.CorePrograms.HashFile(install.Command);
        if (install.CommandSha256.Length > 0 && !string.Equals(command, install.CommandSha256, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"its program {Path.GetFileName(install.Command)} changed after T-Rex installed it";
            return null;
        }
        if (DistributionRecord(install) is not { } record)
        {
            // A RECORD that T-Rex saw at install and is now gone is a change. A layout that never had one can only be checked by its launcher.
            if (install.PackageRecordSha256.Length > 0) { problem = "its package file list (RECORD) is missing"; return null; }
            if (install.CommandSha256.Length > 0) return install;
            var launcherOnly = install with { CommandSha256 = command };
            try { Json.WriteFile(RecordPath(skillId), launcherOnly); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("mcp_package_baseline_failed", ex); }
            return launcherOnly;
        }
        var recordHash = Trex.Core.Connections.CorePrograms.HashFile(record);
        if (install.PackageRecordSha256.Length > 0 && !string.Equals(recordHash, install.PackageRecordSha256, StringComparison.OrdinalIgnoreCase))
        {
            problem = "its package file list (RECORD) changed after T-Rex installed it";
            return null;
        }
        if (ChangedPackageFile(record, Path.Combine(Location(skillId), install.Version)) is { } changed)
        {
            problem = $"its file {changed} changed after T-Rex installed it";
            return null;
        }
        if (install.CommandSha256.Length > 0 && install.PackageRecordSha256.Length > 0) return install;
        var baseline = install with { CommandSha256 = command, PackageRecordSha256 = recordHash };
        try { Json.WriteFile(RecordPath(skillId), baseline); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("mcp_package_baseline_failed", ex); }
        return baseline;
    }

    /// <summary>The RECORD of the installed distribution (name-version.dist-info), or null.</summary>
    internal static string? DistributionRecord(ManagedInstall install)
    {
        var venv = Path.GetDirectoryName(Path.GetDirectoryName(install.Command));
        if (venv is null || !Directory.Exists(venv)) return null;
        var wanted = System.Text.RegularExpressions.Regex.Replace(install.Package, "[-_.]+", "_") + "-" + install.Version + ".dist-info";
        // Windows: venv/Lib/site-packages; macOS and Linux: venv/lib/pythonX.Y/site-packages.
        var sites = new List<string> { Path.Combine(venv, "Lib", "site-packages") };
        var lib = Path.Combine(venv, "lib");
        if (Directory.Exists(lib)) sites.AddRange(Directory.EnumerateDirectories(lib, "python*").Select(folder => Path.Combine(folder, "site-packages")));
        return sites.Select(site => Path.Combine(site, wanted, "RECORD")).FirstOrDefault(File.Exists);
    }

    /// <summary>The first file listed in <paramref name="record"/> whose content no longer matches its hash, or that is missing; null when all match.</summary>
    internal static string? ChangedPackageFile(string record, string installFolder)
    {
        var sitePackages = Path.GetDirectoryName(Path.GetDirectoryName(record)!)!;
        var root = Path.GetFullPath(installFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var line in File.ReadLines(record))
        {
            var parts = line.Split(',');
            if (parts.Length < 2 || !parts[1].StartsWith("sha256=", StringComparison.Ordinal)) continue;
            var file = Path.GetFullPath(Path.Combine(sitePackages, parts[0].Replace('/', Path.DirectorySeparatorChar)));
            var name = parts[0].Replace("../", "");
            if (!file.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return name;
            if (!File.Exists(file)) return name;
            using var stream = File.OpenRead(file);
            var actual = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(stream)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (!string.Equals(actual, parts[1]["sha256=".Length..], StringComparison.Ordinal)) return name;
        }
        return null;
    }

    /// <summary>Where the package would go, for the confirmation dialog.</summary>
    public string Location(string skillId) => System.Text.RegularExpressions.Regex.IsMatch(skillId, "^[a-z0-9][a-z0-9-]{1,62}$")
        ? Path.Combine(Root, skillId) : throw new ArgumentException("Invalid managed package skill id.", nameof(skillId));

    public IDictionary<string, string?> IsolatedToolEnvironment(string skillId)
    {
        var home = Path.Combine(Location(skillId), "runtime-home");
        Directory.CreateDirectory(home);
        var parent = platform.ChildEnvironment();
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "PATH", "PATHEXT", "SystemRoot", "WINDIR", "ComSpec", "SystemDrive", "OS", "NUMBER_OF_PROCESSORS", "LANG" })
            if (parent.TryGetValue(key, out var value)) environment[key] = value;
        foreach (var key in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
            environment[key] = home;
        environment["TEMP"] = environment["TMP"] = environment["TMPDIR"] = home;
        environment["CODEX_HOME"] = Path.Combine(home, ".codex");
        environment["PYTHONUTF8"] = "1";
        environment["PYTHONNOUSERSITE"] = "1";
        environment["GIT_CONFIG_NOSYSTEM"] = "1";
        return environment;
    }

    public async Task<ManagedInstall> InstallAsync(string skillId, PackageRef package, IProgress<string>? progress, CancellationToken cancellationToken,
        string? productName = null, DownloadGroup? parent = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reviewed = package.Kind switch
        {
            "npm" => PackageRef.Parse("npx", [package.Spec]),
            "pypi" => PackageRef.Parse("uvx", ["--from", package.Spec, package.Executable]),
            _ => null,
        };
        if (reviewed is null) throw new InstallFailedException("Review: a valid package name, pinned numeric version and safe executable are required before installation.");
        var folder = Location(skillId);
        var target = Path.Combine(folder, package.Version);
        if (FindPackageLaunch(package, target) is { } existing)
        {
            var recorded = Installed(skillId);
            var verified = recorded is null ? null : VerifiedInstall(skillId, out _);
            var sameInstall = recorded is not null && recorded.Kind == package.Kind && recorded.Package == package.Name && recorded.Version == package.Version
                && recorded.Command == existing.Command && recorded.Arguments.SequenceEqual(existing.Arguments);
            if (sameInstall && verified is not null)
            {
                progress?.Report("Using existing " + package.Spec);
                return verified;
            }
            // A copy that changed after T-Rex installed it is replaced below, never registered again as it is.
            if (!sameInstall || verified is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var location = RecordPath(skillId);
                if (File.Exists(location)) Memory.MemorySelectedFiles.DemandRegular(location);
                var repaired = new ManagedInstall(skillId, package.Kind, package.Name, package.Version, existing.Command, existing.Arguments, DateTimeOffset.UtcNow)
                    { CommandSha256 = Trex.Core.Connections.CorePrograms.HashFile(existing.Command) };
                if (package.Kind == "pypi" && DistributionRecord(repaired) is { } listed) repaired = repaired with { PackageRecordSha256 = Trex.Core.Connections.CorePrograms.HashFile(listed) };
                Json.WriteFile(location, repaired);
                progress?.Report("Restored the install record for " + package.Spec);
                return repaired;
            }
        }
        var packageId = "package-" + skillId + "-" + package.Kind + "-" + package.Version;
        var title = productName ?? package.Name;
        var packageGroup = parent is null ? new DownloadGroup(packageId, title, "Package installation", IsOwner: true)
            : parent with { IsOwner = false };
        if (parent is not null) packageId = parent.Id + "-package";
        var external = downloadManager?.RegisterExternalOperation(packageId,
            title, "Package installation", package.Kind == "npm" ? "npm registry" : "Python Package Index",
            package.Kind == "npm" ? new Uri("https://registry.npmjs.org/") : new Uri("https://pypi.org/"), null,
            target, cancellationToken, packageGroup);
        using var linked = external is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, external.CancellationToken);
        if (external is not null) cancellationToken = linked!.Token;
        // Installed in place (Python launchers record their own folder), with the previous copy of the
        // same version kept aside until the new one works. Other versions stay until the new one is ready.
        var aside = Directory.Exists(target) ? target + ".old-" + Guid.NewGuid().ToString("N")[..6] : null;
        var started = false;
        try
        {
            if (aside is not null) Directory.Move(target, aside);
            started = true;
            Directory.CreateDirectory(target);
            var (launch, python) = package.Kind == "npm"
                ? (await InstallNpmAsync(package, target, Combine(progress, external), cancellationToken).ConfigureAwait(false), "")
                : await InstallPythonAsync(package, target, Combine(progress, external), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var record = new ManagedInstall(skillId, package.Kind, package.Name, package.Version, launch.Command, launch.Arguments, DateTimeOffset.UtcNow)
                { CommandSha256 = Trex.Core.Connections.CorePrograms.HashFile(launch.Command), PythonVersion = python };
            if (package.Kind == "pypi" && DistributionRecord(record) is { } distribution) record = record with { PackageRecordSha256 = Trex.Core.Connections.CorePrograms.HashFile(distribution) };
            Json.WriteFile(RecordPath(skillId), record);
            foreach (var old in Directory.GetDirectories(folder).Where(path => !path.Equals(target, StringComparison.OrdinalIgnoreCase)))
                try { Directory.Delete(old, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            log?.Write("mcp_package_installed", new { skill = skillId, package = package.Spec });
            external?.Complete(installed: true);
            return record;
        }
        catch
        {
            if (cancellationToken.IsCancellationRequested) external?.Cancelled();
            else external?.Fail("Package installer failed.");
            // Roll back: remove the half-installed folder and bring back what was there.
            try { if (started && Directory.Exists(target)) Directory.Delete(target, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { if (aside is not null && Directory.Exists(aside)) Directory.Move(aside, target); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private ManagedLaunch? FindPackageLaunch(PackageRef package, string target)
    {
        try
        {
            if (!Directory.Exists(target)) return null;
            Memory.MemorySelectedFiles.DemandRegular(target);
            if (package.Kind == "npm")
            {
                var node = platform.FindExecutable("node");
                var root = Path.Combine(target, "node_modules", package.Name.Replace('/', Path.DirectorySeparatorChar));
                var manifest = Path.Combine(root, "package.json");
                if (node is null || !File.Exists(manifest)) return null;
                Memory.MemorySelectedFiles.DemandRegular(manifest);
                using var document = JsonDocument.Parse(File.ReadAllText(manifest));
                if (!document.RootElement.TryGetProperty("name", out var name) || name.GetString() != package.Name
                    || !document.RootElement.TryGetProperty("version", out var version) || version.GetString() != package.Version
                    || BinEntry(document.RootElement, package.Name) is not { } entry) return null;
                var script = ResolvePackageBin(root, entry);
                return File.Exists(script) ? new(node, [script, .. package.RestArguments]) : null;
            }

            var windows = platform.Os == OsKind.Windows;
            var environment = Path.Combine(target, "venv");
            var scripts = Path.Combine(environment, windows ? "Scripts" : "bin");
            var executable = Path.Combine(scripts, package.Executable + (windows ? ".exe" : ""));
            var python = Path.Combine(scripts, windows ? "python.exe" : "python");
            if (!File.Exists(executable) || !File.Exists(python)) return null;
            Memory.MemorySelectedFiles.DemandRegular(executable);
            foreach (var required in package.RequiredScripts)
                if (!File.Exists(Path.Combine(scripts, required + (windows ? ".exe" : "")))) return null;
            var prefix = System.Text.RegularExpressions.Regex.Replace(package.Name.ToLowerInvariant(), "[-_.]+", "_");
            var distribution = prefix + "-" + package.Version + ".dist-info";
            var lib = Path.Combine(environment, windows ? "Lib" : "lib");
            if (!Directory.Exists(lib)) return null;
            IEnumerable<string> packages = windows ? [Path.Combine(lib, "site-packages")]
                : Directory.EnumerateDirectories(lib, "python*").Select(directory => Path.Combine(directory, "site-packages"));
            if (!packages.Any(directory => File.Exists(Path.Combine(directory, distribution, "METADATA")))) return null;
            return new(executable, package.RestArguments);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException) { return null; }
    }

    private static IProgress<string>? Combine(IProgress<string>? progress, DownloadManager.ExternalDownloadOperation? operation) =>
        progress is null && operation is null ? null : new CombinedProgress(progress, operation);

    private sealed class CombinedProgress(IProgress<string>? progress, DownloadManager.ExternalDownloadOperation? operation) : IProgress<string>
    {
        public void Report(string value) { progress?.Report(value); operation?.ReportProgress(value); }
    }

    /// <summary>The installed core programs (Skill Security Scanner, Graphify) with the executable hash recorded at install.</summary>
    public IReadOnlyList<CoreProgram> CorePrograms() =>
        Trex.Core.Connections.CorePrograms.Ids.Select(Installed).OfType<ManagedInstall>()
            .Where(install => install.CommandSha256.Length == 64)
            .Select(install => new CoreProgram(install.SkillId, install.Command, install.CommandSha256)).ToArray();

    public bool Remove(string skillId)
    {
        var folder = Location(skillId);
        if (!Directory.Exists(folder)) return false;
        try { Directory.Delete(folder, recursive: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Error("mcp_package_remove_failed", ex); return false; }
    }

    private async Task<ManagedLaunch> InstallNpmAsync(PackageRef package, string staging, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var npm = platform.FindExecutable("npm") ?? throw new InstallFailedException("Node.js (npm) is needed first.");
        var node = platform.FindExecutable("node") ?? throw new InstallFailedException("Node.js is needed first.");
        progress?.Report($"npm install {package.Spec}");
        File.WriteAllText(Path.Combine(staging, "package.json"), "{\"private\":true}");
        // Package lifecycle scripts are disabled; any additional setup needs its own reviewed action.
        await RunAsync(npm, ["install", package.Spec, "--ignore-scripts", "--no-audit", "--no-fund", "--omit=dev", "--prefix", staging], staging, $"Install {package.Spec}", cancellationToken, Path.GetDirectoryName(node)).ConfigureAwait(false);
        var manifest = Path.Combine(staging, "node_modules", package.Name.Replace('/', Path.DirectorySeparatorChar), "package.json");
        if (!File.Exists(manifest)) throw new InstallFailedException($"npm finished but {package.Name} is not in the install folder.");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, cancellationToken).ConfigureAwait(false));
        var entry = BinEntry(document.RootElement, package.Name) ?? throw new InstallFailedException($"{package.Name} declares no program to start.");
        var script = ResolvePackageBin(Path.GetDirectoryName(manifest)!, entry);
        if (!File.Exists(script)) throw new InstallFailedException($"{package.Name}'s program file is missing ({entry}).");
        // Started as "node script": no shell or .cmd wrapper is involved.
        return new ManagedLaunch(node, [script, .. package.RestArguments]);
    }

    internal static string ResolvePackageBin(string packageFolder, string entry)
    {
        var root = Path.GetFullPath(packageFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(entry)) throw new InvalidOperationException("Package executable must be relative to its package.");
        var script = Path.GetFullPath(Path.Combine(root, entry));
        if (!script.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Package executable escapes its package folder.");
        for (var current = script; current.Length > 0; current = Path.GetDirectoryName(current) ?? "")
            if (File.Exists(current) || Directory.Exists(current))
            {
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Package executable contains a linked path.");
            }
        return script;
    }

    /// <summary>The "bin" entry of package.json: the only one, or the one named after the package.</summary>
    internal static string? BinEntry(JsonElement manifest, string packageName)
    {
        if (!manifest.TryGetProperty("bin", out var bin)) return null;
        if (bin.ValueKind == JsonValueKind.String) return bin.GetString();
        if (bin.ValueKind != JsonValueKind.Object) return null;
        var entries = bin.EnumerateObject().ToList();
        var unscoped = packageName.Contains('/') ? packageName[(packageName.IndexOf('/') + 1)..] : packageName;
        return (entries.FirstOrDefault(item => item.Name == unscoped).Value.ValueKind == JsonValueKind.String ? entries.First(item => item.Name == unscoped) : entries.FirstOrDefault()).Value.GetString();
    }

    private async Task<(ManagedLaunch Launch, string Python)> InstallPythonAsync(PackageRef package, string staging, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var uv = platform.FindExecutable("uv") ?? throw new InstallFailedException("uv is needed first.");
        var venv = Path.Combine(staging, "venv");
        // uv and any build code it runs get the allowlisted environment and the network settings only, never the user's tokens.
        var environment = ManagedPythonLock.InstallEnvironment(platform);
        // One rule for every managed install: uv fetches the interpreter it needs and keeps it under T-Rex's data root, so the machine's own python
        // never decides whether a package installs. The graphifyy-only carve-out this replaces is how the fault survived for the other packages.
        var runtime = Path.Combine(platform.Paths.DataRoot, "runtimes", "python");
        Directory.CreateDirectory(runtime);
        Memory.MemorySelectedFiles.DemandRegular(runtime);
        environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(runtime, "python");
        environment["UV_CACHE_DIR"] = Path.Combine(runtime, "cache");
        environment["UV_PYTHON_CACHE_DIR"] = Path.Combine(runtime, "archives");
        environment["UV_PYTHON_NO_REGISTRY"] = "1";
        var create = VenvArguments(venv, package.PythonSpec);
        progress?.Report("Creating a private Python environment (uv venv)");
        await RunAsync(uv, create, staging, "uv venv", cancellationToken, environment: environment).ConfigureAwait(false);
        var python = platform.Os == OsKind.Windows ? Path.Combine(venv, "Scripts", "python.exe") : Path.Combine(venv, "bin", "python");
        var version = await PythonVersionAsync(python, staging, cancellationToken).ConfigureAwait(false);
        progress?.Report(version.Length > 0 ? $"Using Python {version} (T-Rex provides {package.PythonSpec})" : "Using the Python T-Rex provides");
        // Copies instead of hard links: a file held open by a virus scanner cannot break the install.
        var spec = package.Spec;
        try
        {
            if (ManagedPythonLock.For(package.Name, package.Version) is { } locked)
            {
                // T-Rex's own packages install from their reviewed lock: every version and hash fixed, no source builds beyond the listed ones.
                var requirements = Path.Combine(staging, "requirements.lock.txt");
                await File.WriteAllTextAsync(requirements, locked.Text, cancellationToken).ConfigureAwait(false);
                progress?.Report($"uv pip install {spec} (locked: {locked.Packages.Count} packages, hashes required)");
                await RunAsync(uv, ["pip", "install", "--python", python, "--link-mode", "copy", .. locked.InstallArguments(requirements)], staging, $"Install {spec} (locked)",
                    cancellationToken, environment: environment).ConfigureAwait(false);
            }
            else
            {
                progress?.Report($"uv pip install {spec}");
                await RunAsync(uv, ["pip", "install", "--python", python, "--link-mode", "copy", spec], staging, $"Install {spec}", cancellationToken, environment: environment).ConfigureAwait(false);
            }
        }
        catch (InstallFailedException failed) when (version.Length > 0)
        {
            // The tool's own resolver text says nothing a person can act on. The sentence in front names the interpreter T-Rex used.
            throw new InstallFailedException(PythonFailureLead(version) + " " + failed.Message);
        }
        var executable = platform.Os == OsKind.Windows ? Path.Combine(venv, "Scripts", package.Executable + ".exe") : Path.Combine(venv, "bin", package.Executable);
        if (!File.Exists(executable)) throw new InstallFailedException($"{package.Name} installed but its program '{package.Executable}' was not found.");
        return (new ManagedLaunch(executable, package.RestArguments), version);
    }

    /// <summary>
    /// The venv command every managed Python install runs. It always names the interpreter, so no install can fall back to whichever python the machine
    /// happens to have. The range comes from the entry asking for the install, which may narrow or widen the default, and the default lives in one
    /// place for an entry that says nothing.
    /// </summary>
    internal static IReadOnlyList<string> VenvArguments(string venv, string pythonSpec) =>
        ["venv", venv, "--quiet", "--python", pythonSpec.Length > 0 ? pythonSpec : ManagedPythonLock.PythonSpec];

    /// <summary>
    /// A sentence a person can act on, in front of the tool's own text: which interpreter T-Rex used, and that the package wanted a different one.
    /// </summary>
    internal static string PythonFailureLead(string version) =>
        $"This package needs a Python T-Rex could not provide; T-Rex used Python {version}. The installer's own message follows.";

    /// <summary>The interpreter a private environment actually got, so a failure can name it instead of blaming the package.</summary>
    private async Task<string> PythonVersionAsync(string python, string directory, CancellationToken cancellationToken)
    {
        try
        {
            var result = await runner.RunAsync(new ProcessRequest
            {
                FileName = python, Arguments = ["-c", "import sys;print('%d.%d.%d' % sys.version_info[:3])"],
                WorkingDirectory = directory, Timeout = TimeSpan.FromSeconds(30), Label = "python version",
            }, cancellationToken).ConfigureAwait(false);
            var text = result.Stdout.Trim();
            return result.Succeeded && text.Length is > 0 and < 32 ? text : "";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }

    private async Task RunAsync(string file, IReadOnlyList<string> arguments, string directory, string label, CancellationToken cancellationToken,
        string? firstOnPath = null, IDictionary<string, string?>? environment = null)
    {
        environment ??= platform.ChildEnvironment();
        if (firstOnPath is { Length: > 0 })
        {
            var key = OperatingSystem.IsWindows() ? "Path" : "PATH";
            environment[key] = firstOnPath + Path.PathSeparator + (environment.TryGetValue(key, out var path) ? path : "");
        }
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = file, Arguments = arguments, WorkingDirectory = directory, Timeout = TimeSpan.FromMinutes(10), Label = label,
            Environment = environment,
        }, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded) return;
        var text = (result.Stderr + "\n" + result.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => !item.Contains("complete log of this run", StringComparison.OrdinalIgnoreCase)).ToList();
        // The most telling line: npm's own message (not its log location or "command failed"), else the last line.
        var line = text.LastOrDefault(item => (item.Contains("error", StringComparison.OrdinalIgnoreCase) || item.Contains("ERR!", StringComparison.Ordinal))
            && !item.EndsWith("command failed", StringComparison.OrdinalIgnoreCase) && !item.Contains("error code", StringComparison.OrdinalIgnoreCase)
            && !item.Contains("error path", StringComparison.OrdinalIgnoreCase) && !item.Contains("error command", StringComparison.OrdinalIgnoreCase))
            ?? text.LastOrDefault() ?? result.ErrorMessage;
        throw new InstallFailedException($"{label} failed: {Redactor.Redact(line.Length > 400 ? line[..400] : line)}");
    }
}
