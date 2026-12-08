using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A draft's files belong to the project that has the draft. Switching projects used to drop the incoming project's
/// draft, and the "put them back" chip could offer the other project's files in the project it just switched to.
/// </summary>
public sealed class DraftAttachmentsFollowTheProjectTests
{
    [Fact]
    public void A_project_draft_survives_a_round_trip_and_never_follows_you_to_another_project()
    {
        var root = Path.Combine(Path.GetTempPath(), "draft-follows-" + Guid.NewGuid().ToString("N"));
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.CheckForUpdates = false;
        var firstFile = Path.Combine(root, "first.png");
        var secondFile = Path.Combine(root, "second.png");
        var workspace = new Workspace(core);
        try
        {
            workspace.OpenProject(first);
            workspace.PendingAttachments.Add(firstFile);
            workspace.OpenProject(second);
            Assert.Empty(workspace.PendingAttachments);
            Assert.Empty(workspace.LastChatAttachments);

            workspace.PendingAttachments.Add(secondFile);
            workspace.OpenProject(first);
            Assert.Equal(new[] { firstFile }, workspace.PendingAttachments);
            Assert.Empty(workspace.LastChatAttachments);
        }
        finally { workspace.Shutdown(); }
    }
}
