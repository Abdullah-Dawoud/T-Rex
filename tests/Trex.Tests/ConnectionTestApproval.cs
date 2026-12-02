using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Stands in for the user who approves the one exact connection-test call T-Rex shows. The fixture server's list_items is not on
/// T-Rex's reviewed list, so a test that expects the call to run must approve it like a person would.
/// </summary>
internal static class ConnectionTestApproval
{
    public static Task<bool> ListItems(McpCallApproval call, CancellationToken _) =>
        Task.FromResult(call.Tool == "list_items" && call.ArgumentsPreview == "{}");
}
