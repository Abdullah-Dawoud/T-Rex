using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// "New request" must put an empty chat in front. It emptied the box and left the previous chat open, so the screen went on drawing the chat
/// the person had just left, Execution card and all, above a request they had not sent yet.
/// </summary>
public sealed class NewRequestTests
{
    [AvaloniaFact]
    public void New_request_puts_an_empty_chat_in_front()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-new-request-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Notifications.Enabled = false;
        core.SaveSettings(core.Settings);
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            var chat = new Session { Id = "chat-before", Project = project, Status = SessionStatus.Complete, Request = "Save a file named hello.txt" };
            Assert.True(core.Sessions.Save(chat));
            workspace.ShowSession(chat);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("chat-before", workspace.Session?.Id);
            var composerBefore = workspace.ComposerChatId;

            main.NewRequest();
            Dispatcher.UIThread.RunJobs();

            // No chat in front, and the box belongs to a new chat rather than to the one that was open.
            Assert.Null(workspace.Session);
            Assert.NotEqual("chat-before", workspace.ComposerChatId);
            Assert.NotEqual(composerBefore, workspace.ComposerChatId);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}
