using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Opening a chat from a list or from Activity is a read. The person pressed a control that says "Open", so nothing may be created and nothing
/// may run: a navigation that starts a run spends money nobody asked it to spend.
/// </summary>
public sealed class OpenFromActivityTests
{
    [AvaloniaFact]
    public void Opening_a_saved_chat_writes_no_session_file_and_starts_nothing()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-open-" + Guid.NewGuid().ToString("N"));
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
            var saved = new Session
            {
                Id = "20261209-063224-e14d6e", Project = project, Status = SessionStatus.Interrupted,
                Request = "Create z9.txt in this project with one line: hello z9",
            };
            Assert.True(core.Sessions.Save(saved));
            string[] Ids() => core.Sessions.List().Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var before = Ids();

            workspace.ShowSession(core.Sessions.Load(saved.Id)!);

            // The same list of chats, not one more: opening created no session.
            Assert.Equal(before, Ids());
            // The chat that was asked for is the one on screen, and nothing is running.
            Assert.Equal(saved.Id, workspace.Session?.Id);
            Assert.False(workspace.IsRunning);
            Assert.Empty(workspace.PendingApprovals);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}
