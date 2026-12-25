using System.Collections.Concurrent;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

/// <summary>A newer version of an installed agent.</summary>
public sealed record AgentUpdate(string Installed, string Latest, PackageSize? Size);

/// <summary>
/// Says when an agent's own program is old, and updates it with the vendor's own command after the person agreed. An old program knows only
/// the models of its day: T-Rex can ask it for its list as often as it likes and never see the new ones.
/// </summary>
public sealed class AgentUpdates(IPlatformService platform, ProcessRunner runner, AgentInstaller installer, TrexLog? log = null)
{
    private readonly ConcurrentDictionary<string, (long At, string Version, AgentUpdate? Update)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The update found by the last check, if the agent is still at the version that was checked.</summary>
    public AgentUpdate? Known(AgentDetection detection) =>
        _known.TryGetValue(detection.Id, out var known) && known.Version == detection.Version ? known.Update : null;

    /// <summary>Asks at most every few hours. Null when the agent is current, or nothing can be said about it.</summary>
    public async Task<AgentUpdate?> CheckAsync(IAgentAdapter adapter, AgentDetection detection, CancellationToken cancellationToken)
    {
        if (detection.Path is null || Package(adapter, detection.Version) is not { } package) return null;
        if (_known.TryGetValue(adapter.Id, out var known) && known.Version == detection.Version && Environment.TickCount64 - known.At < 6 * 3_600_000) return known.Update;
        if (await NpmRegistry.LatestAsync(package, cancellationToken).ConfigureAwait(false) is not { } latest) return null;
        var update = IsNewer(latest, detection.Version)
            ? new AgentUpdate(detection.Version, latest, await NpmRegistry.SizeAsync(package, cancellationToken).ConfigureAwait(false)) : null;
        _known[adapter.Id] = (Environment.TickCount64, detection.Version, update);
        return update;
    }

    /// <summary>The package whose newest version the installed one is compared with. OpenCode 1 and 2 are published as two packages.</summary>
    internal static string? Package(IAgentAdapter adapter, string version) =>
        adapter is OpenCodeAdapter && OpenCodeAdapter.MajorVersion(version) is 0 or 1 ? OpenCodeAdapter.FirstPackage : adapter.Setup.NpmPackage;

    internal static bool IsNewer(string latest, string installed)
    {
        static Version? Read(string text) => System.Text.RegularExpressions.Regex.Match(text, @"\d+\.\d+(\.\d+)?") is { Success: true } match
            && Version.TryParse(match.Value, out var version) ? version : null;
        return Read(latest) is { } newest && Read(installed) is { } have && newest > have;
    }

    /// <summary>The command as the person sees it before agreeing.</summary>
    public static string CommandText(IAgentAdapter adapter, AgentDetection detection) => adapter.Setup.UpdateArguments is { } arguments
        ? Path.GetFileNameWithoutExtension(detection.Path) + " " + string.Join(' ', arguments) : "npm install --global " + adapter.Setup.NpmPackage;

    /// <summary>One line for a model list: the newest models may need the newer program. Empty when the agent is current.</summary>
    public string Notice(IAgentAdapter adapter, AgentDetection detection) => Known(detection) is { } update
        ? $"{adapter.Name} {update.Installed} is installed and {update.Latest} is out. The newest models can need it: update it on the Agents page." : "";

    public async Task<(bool Success, string Message)> UpdateAsync(IAgentAdapter adapter, AgentDetection detection, CancellationToken cancellationToken)
    {
        _known.TryRemove(adapter.Id, out _);
        if (detection.Path is null) return (false, adapter.Name + " is not installed.");
        if (adapter.Setup.UpdateArguments is not { } arguments) return await installer.InstallAsync(adapter, cancellationToken).ConfigureAwait(false);
        log?.Write("agent_update_started", new { agent = adapter.Id, from = detection.Version });
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = detection.Path, Arguments = arguments, WorkingDirectory = platform.Paths.DataRoot.EnsureDirectory(),
            Timeout = TimeSpan.FromMinutes(10), MaxCaptureChars = 64 * 1024, Label = "Update " + adapter.Name, Environment = platform.ChildEnvironment(),
        }, cancellationToken).ConfigureAwait(false);
        log?.Write("agent_update_finished", new { agent = adapter.Id, outcome = result.Outcome.ToString(), exit = result.ExitCode });
        if (result.Succeeded) return (true, "");
        var said = (result.Stderr + "\n" + result.Stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? result.ErrorMessage;
        return (false, $"{adapter.Name}'s own update command did not finish: {Redactor.Redact(said)}");
    }
}
