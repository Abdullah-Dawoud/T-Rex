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

    private static string VenvBin(string dataRoot) => Path.Combine(VenvDirectory(dataRoot), OperatingSystem.IsWindows() ? "Scripts" : "bin");
    private static string NpmBin(string dataRoot) => Path.Combine(NpmPrefix(dataRoot), "node_modules", ".bin");

    /// <summary>Folders that hold programs T-Rex installed. They are searched for commands and put first on the PATH of agent runs.</summary>
    public static IReadOnlyList<string> BinDirectories(string dataRoot) => [VenvBin(dataRoot), NpmBin(dataRoot), Path.Combine(Root(dataRoot), "tools", "bin")];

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
            if (check.Succeeded) return existing;
            log("T-Rex's Python environment is damaged. Recreating it.");
        }
        var system = platform.FindExecutable("python") ?? (OperatingSystem.IsWindows() ? null : platform.FindExecutable("python3"))
            ?? throw new ManagedInstallException("Python 3 was not found on this computer. Install Python 3.9 or newer once; T-Rex then keeps its own environment.");
        Directory.CreateDirectory(Root(data));
        log("Creating T-Rex's Python environment: " + VenvDirectory(data));
        var created = await RunAsync(system, ["-m", "venv", "--clear", VenvDirectory(data)], "create python environment", log, token, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        if (!created.Succeeded) throw new ManagedInstallException("Could not create the Python environment (exit code " + (created.ExitCode?.ToString() ?? "unknown") + "). " + Tail(created));
        return VenvPython(data) ?? throw new ManagedInstallException("The Python environment was created but has no python program inside it.");
    }

    public async Task PipInstallAsync(string package, Action<string> log, CancellationToken token)
    {
        var python = await EnsureVenvAsync(log, token).ConfigureAwait(false);
        log("Running: python -m pip install " + package + "  (T-Rex Python environment)");
        var result = await RunAsync(python, ["-m", "pip", "install", "--disable-pip-version-check", "--no-input", "--ignore-installed", package], "pip install " + package, log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
        if (!result.Succeeded) throw new ManagedInstallException("pip failed (exit code " + (result.ExitCode?.ToString() ?? "unknown") + "). " + Tail(result));
    }

    public async Task NpmInstallAsync(IReadOnlyList<string> packages, Action<string> log, CancellationToken token)
    {
        var npm = platform.FindExecutable("npm") ?? throw new ManagedInstallException("npm was not found. Install Node.js once (nodejs.org); T-Rex then keeps its own tools folder.");
        var prefix = NpmPrefix(platform.Paths.DataRoot);
        Directory.CreateDirectory(prefix);
        log("Running: npm install " + string.Join(' ', packages) + "  (" + prefix + ")");
        var arguments = new List<string> { "install", "--prefix", prefix, "--no-audit", "--no-fund", "--loglevel=error" };
        arguments.AddRange(packages);
        var result = await RunAsync(npm, arguments, "npm install " + string.Join(' ', packages), log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
        if (!result.Succeeded) throw new ManagedInstallException("npm failed (exit code " + (result.ExitCode?.ToString() ?? "unknown") + "). " + Tail(result));
    }

    public async Task WingetInstallAsync(string id, Action<string> log, CancellationToken token)
    {
        var winget = platform.FindExecutable("winget") ?? throw new ManagedInstallException("winget was not found. Install \"App Installer\" from the Microsoft Store, or use the project's own download page.");
        log("Running: winget install --id " + id);
        var result = await RunAsync(winget, ["install", "--id", id, "-e", "--accept-source-agreements", "--accept-package-agreements"], "winget install " + id, log, token, TimeSpan.FromMinutes(15)).ConfigureAwait(false);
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
