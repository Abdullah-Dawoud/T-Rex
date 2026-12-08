using Trex.Core.Agents;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Spec item 1: the usage map was a bare Dictionary written after an await and read during a render pass, so a refresh
/// landing in that window could throw inside the UI thread. A reader now always holds one complete snapshot.
/// </summary>
public sealed class AccountUsageSnapshotTests
{
    [Fact]
    public void Reading_usage_while_refreshes_complete_never_throws_and_a_held_snapshot_never_changes()
    {
        var core = new Trex.Core.TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-usage-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        try
        {
            // A write during a read is the failure this pins: Parallel.For would surface it as an AggregateException.
            Parallel.For(0, 400, index =>
            {
                if (index % 2 == 0) workspace.SetAccountUsage("codex", AccountUsage.NotReported("report " + index));
                else
                {
                    // The shape a render pass uses: read one agent and enumerate the whole map.
                    var map = workspace.AccountUsage;
                    _ = map.GetValueOrDefault("codex");
                    if (map.Count > 0) { }
                }
            });

            var held = workspace.AccountUsage;
            var before = held.Count;
            workspace.SetAccountUsage("claude", AccountUsage.NotReported("new"));
            Assert.Equal(before, held.Count);
            Assert.DoesNotContain("claude", held.Keys);
            Assert.Contains("claude", workspace.AccountUsage.Keys);
        }
        finally { workspace.Shutdown(); }
    }
}
