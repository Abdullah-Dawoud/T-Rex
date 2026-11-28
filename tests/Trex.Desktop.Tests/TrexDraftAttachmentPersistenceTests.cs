using Trex.Core;
using Trex.Core.Attachments;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexDraftAttachmentPersistenceTests
{
    [Fact]
    public void Projectless_draft_restores_missing_paths_and_caps_at_twenty_after_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-draft-attachments-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.CheckForUpdates = false;
        var missing = Enumerable.Range(0, 22).Select(index => Path.Combine(root, "gone-" + index + ".png")).ToArray();
        var workspace = new Workspace(core);
        try
        {
            foreach (var path in missing) workspace.PendingAttachments.Add(path);
            Assert.Equal(20, workspace.PendingAttachments.Count);
            Assert.Equal(missing.Take(20), workspace.PendingAttachments);
            workspace.Shutdown();

            var restored = new Workspace(core);
            try
            {
                Assert.Equal(missing.Take(20), restored.PendingAttachments);
                Assert.All(restored.PendingAttachments, path => Assert.False(File.Exists(path)));
            }
            finally { restored.Shutdown(); }
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Draft_attachments_restore_for_each_project_and_projectless_chat_when_switching()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-draft-projects-" + Guid.NewGuid().ToString("N"));
        var projectA = Path.Combine(root, "project-a");
        var projectB = Path.Combine(root, "project-b");
        Directory.CreateDirectory(projectA);
        Directory.CreateDirectory(projectB);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.CheckForUpdates = false;
        var chatDraft = Path.Combine(root, "missing-chat-draft.png");
        var draftA = Path.Combine(root, "missing-a.png");
        var draftB = Path.Combine(root, "missing-b.png");
        var workspace = new Workspace(core);
        try
        {
            workspace.PendingAttachments.Add(chatDraft);
            workspace.OpenProject(projectA);
            workspace.PendingAttachments.Add(draftA);
            workspace.OpenProject(projectB);
            Assert.Empty(workspace.PendingAttachments);
            workspace.PendingAttachments.Add(draftB);
            workspace.OpenProject(projectA);
            Assert.Equal(new[] { draftA }, workspace.PendingAttachments);
            workspace.ClearProject();
            Assert.Equal(new[] { chatDraft }, workspace.PendingAttachments);
            workspace.OpenProject(projectB);
            Assert.Equal(new[] { draftB }, workspace.PendingAttachments);
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Showing_saved_session_restores_its_attachment_metadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-session-attachments-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core);
        var session = new Session
        {
            Projectless = true,
            InputAttachments = [new Attachment { Path = Path.Combine(root, "staged.png"), Name = "photo.png", Kind = AttachmentKind.Image, Size = 12 }],
        };
        try
        {
            workspace.ShowSession(session);
            Assert.Equal(session.InputAttachments, workspace.LastAttachments);
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
