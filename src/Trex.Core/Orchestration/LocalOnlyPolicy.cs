using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>
/// What "nothing is sent to cloud services" means for one request. The Local only routing preset and a local-first department both use it: the
/// request policy loses network, browser, computer control and external communication, and also its shell and whole-computer reads, because one
/// shell command can send any file anywhere and reading the whole computer is what that command would read. Filtering the agents alone was not
/// enough: the request kept its network permission, so the hosted search server T-Rex adds by default still came with it and the mode's own promise
/// was false.
/// </summary>
public static class LocalOnlyPolicy
{
    /// <summary>The promise this policy makes, and the only wording a screen may use for it.</summary>
    public const string Promise = "Local only: nothing leaves this computer";

    /// <summary>What this policy keeps off so the promise holds. A screen that shows the promise shows this too.</summary>
    public const string LockNote =
        "Commands and whole-computer reads stay off in this mode: one command can send anything anywhere, and reading the whole computer is what "
        + "that command would reach for. A task that needs a shell needs a team that is not Local only, or Local only routing turned off.";

    /// <summary>The same settings with everything that reaches another computer turned off; the user's other switches are kept as they are.</summary>
    public static PermissionSettings Narrow(PermissionSettings user) => new()
    {
        ReadFiles = user.ReadFiles, WriteProject = user.WriteProject,
        ReadOutsideProject = user.ReadOutsideProject, OutsideFolders = [.. user.OutsideFolders],
        ReadWholeComputer = false,
        RunCommands = false, McpTools = user.McpTools,
        Network = false, Browser = false, ComputerControl = false, ExternalCommunication = false,
        DestructiveActions = user.DestructiveActions,
    };

    /// <summary>Only the tool servers that run on this computer.</summary>
    public static IReadOnlyList<McpServerSpec> LocalServers(IReadOnlyList<McpServerSpec> servers) =>
        [.. servers.Where(server => !server.IsRemote)];
}
