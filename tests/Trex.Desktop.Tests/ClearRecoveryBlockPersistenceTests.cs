using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The clear button is the way out of a chat that stopped before running. Clearing it only in memory left the saved copy carrying
/// "write inspection required" with an unchanged file, so a restart brought the block back and the chat was stuck again.
/// </summary>
public sealed class ClearRecoveryBlockPersistenceTests
{
    private static Session Blocked()
    {
        var session = new Session { Status = SessionStatus.ExecutionReview, Mode = "ask", Request = "List the files" };
        session.RecoveryCheckpoints.Add(new() { WriteInspectionRequired = true, Reason = "Blocked: write inspection required" });
        return session;
    }

    private static bool StillBlocks(Session? session) =>
        session is not null && session.RecoveryCheckpoints.Any(item => item.BlocksWrites || item.WriteInspectionRequired);

    [Fact]
    public void Clearing_a_block_rewrites_the_saved_session()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-clear-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        try
        {
            var session = Blocked();
            Assert.True(core.Sessions.Save(session));
            workspace.ClearRecoveryBlocks(session);
            Assert.False(StillBlocks(core.Sessions.Load(session.Id)));
        }
        finally { workspace.Shutdown(); }
    }

    [Fact]
    public void A_block_left_only_in_the_saved_copy_is_cleared_too()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-clear-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        try
        {
            var session = Blocked();
            Assert.True(core.Sessions.Save(session));
            // The copy on screen was already clean: the run in this chat never carried the block forward.
            session.RecoveryCheckpoints.Clear();
            workspace.ClearRecoveryBlocks(session);
            Assert.False(StillBlocks(core.Sessions.Load(session.Id)));
        }
        finally { workspace.Shutdown(); }
    }
}
