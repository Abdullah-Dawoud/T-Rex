using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>
/// What "nothing is sent to cloud services" means for one request. The Local only routing preset and a local-first department both use it: the
/// request policy loses network, browser and computer control, and every remote tool server is removed. Filtering the agents alone was not enough:
/// the request kept its network permission, so the hosted search server T-Rex adds by default still came with it and the mode's own promise was false.
/// </summary>
public static class LocalOnlyPolicy
{
    /// <summary>The same settings with everything that reaches another computer turned off; the user's other switches are kept as they are.</summary>
    public static PermissionSettings Narrow(PermissionSettings user) => new()
    {
        ReadFiles = user.ReadFiles, WriteProject = user.WriteProject,
        ReadOutsideProject = user.ReadOutsideProject, OutsideFolders = [.. user.OutsideFolders],
        ReadWholeComputer = user.ReadWholeComputer,
        RunCommands = user.RunCommands, McpTools = user.McpTools,
        Network = false, Browser = false, ComputerControl = false, ExternalCommunication = false,
        DestructiveActions = user.DestructiveActions,
    };

    /// <summary>Only the tool servers that run on this computer.</summary>
    public static IReadOnlyList<McpServerSpec> LocalServers(IReadOnlyList<McpServerSpec> servers) =>
        [.. servers.Where(server => !server.IsRemote)];
}
