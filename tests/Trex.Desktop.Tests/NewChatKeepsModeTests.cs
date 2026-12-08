using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 48 and 49: a new chat silently reset the mode to Auto and kept the previous chat's file attached,
/// so an old file could ride on a request it was never chosen for.
/// </summary>
public sealed class NewChatKeepsModeTests
{
    private static (Workspace Workspace, string Root) Create()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-new-chat-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, project);
        return (workspace, root);
    }

    [Fact]
    public void The_mode_survives_a_new_chat()
    {
        var (workspace, root) = Create();
        try
        {
            workspace.SetMode(ChatMode.Build);
            workspace.ClearSession();
            Assert.Equal(ChatMode.Build, workspace.Mode);
        }
        finally { workspace.Shutdown(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }

    [Fact]
    public void A_new_chat_does_not_keep_the_previous_files()
    {
        var (workspace, root) = Create();
        try
        {
            var file = Path.Combine(root, "notes.txt");
            File.WriteAllText(file, "fixture");
            workspace.PendingAttachments.Add(file);
            workspace.ClearSession();
            Assert.Empty(workspace.PendingAttachments);
            Assert.Equal([file], workspace.LastChatAttachments);
        }
        finally { workspace.Shutdown(); try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
