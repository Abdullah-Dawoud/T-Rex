using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class SidebarLayoutTests
{
    [AvaloniaFact]
    public void New_chat_sits_beside_Home_as_its_own_quiet_button()
    {
        var home = Path.Combine(Path.GetTempPath(), "sidebar-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.UpdateLayout();
            var buttons = main.GetVisualDescendants().OfType<Button>().ToList();
            var newChat = Assert.Single(buttons, button => AutomationProperties.GetName(button) == "New chat");
            var homeButton = Assert.Single(buttons, button => AutomationProperties.GetName(button) == "Home");
            // One row, two separate buttons: Home on the left, New chat to its right.
            Assert.Same(newChat.Parent, homeButton.Parent);
            var row = Assert.IsType<Grid>(newChat.Parent);
            Assert.Equal(0, Grid.GetColumn(homeButton));
            Assert.Equal(1, Grid.GetColumn(newChat));
            // It is a navigation-style button, not the bright accent pill it used to be.
            Assert.DoesNotContain("primary", newChat.Classes);
            Assert.Equal(32, newChat.Width);
            Assert.Equal(32, newChat.Height);
            Assert.Equal("New chat", ToolTip.GetTip(newChat)?.ToString());
            Assert.IsNotType<TextBlock>(newChat.Content); // icon only, no "New chat" label
            Assert.True(row.ColumnDefinitions[0].Width.IsStar); // Home takes the remaining width
            Assert.True(row.ColumnDefinitions[1].Width.IsAuto);
            // The conversation list no longer carries its own New chat button.
            Assert.Single(buttons, button => AutomationProperties.GetName(button) == "New chat");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_sidebar_New_chat_button_starts_a_chat_with_no_project()
    {
        // The tester pressed "+" on 3341b8d772 with a trex-demo chat in front and got a new chat that still carried the trex-demo chip and the
        // "Working in trex-demo" heading. MainWindow.NewRequest had been fixed, but the sidebar button was wired to ConversationList.NewChat,
        // which only emptied the composer. This presses the button itself, not the method I believed it called.
        var root = Path.Combine(Path.GetTempPath(), "sidebar-new-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.Notifications.Enabled = false;
        core.SaveSettings(core.Settings);
        var workspace = new Workspace(core, project); var main = new MainWindow(workspace);
        try
        {
            main.Show(); main.UpdateLayout();
            var chat = new Session { Id = "chat-in-project", Project = project, Status = SessionStatus.Complete, Request = "Save a file named hello.txt" };
            Assert.True(core.Sessions.Save(chat));
            workspace.ShowSession(chat);
            main.Navigate("home");
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.NotNull(workspace.Project);

            var newChat = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "New chat");
            newChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();

            // No project, no chat in front, and the heading offers a choice instead of naming the folder it inherited.
            Assert.Null(workspace.Project);
            Assert.Null(workspace.Session);
            Assert.Contains("Choose a project, or start a chat", main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_composer_keeps_its_toolbar_Send_and_Dictate_and_has_no_conversation_actions_chevron()
    {
        // The button is hidden on a computer with no microphone (a build machine); the layout is what is tested here, not the hardware.
        Trex.Desktop.Ui.DictationFactory.Override = _ => (null, "test");
        var home = Path.Combine(Path.GetTempPath(), "composer-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.UpdateLayout();
            var names = main.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToList();
            Assert.Contains("Send", names);
            Assert.Contains("Dictate", names);
            Assert.Contains("Attach a file", names);
            Assert.DoesNotContain("Conversation actions", names);
        }
        finally { Trex.Desktop.Ui.DictationFactory.Override = null; main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_agent_list_is_returned_at_once_even_when_it_is_stale_and_the_rebuild_runs_in_the_background()
    {
        var home = Path.Combine(Path.GetTempPath(), "members-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null);
        try
        {
            var first = workspace.Members();
            Thread.Sleep((int)Workspace.MembersLifetime.TotalMilliseconds + 150);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var stale = workspace.Members();
            watch.Stop();
            Assert.Same(first, stale);              // the last team, with no rebuild on the UI thread
            Assert.True(watch.ElapsedMilliseconds < 16, $"Members() took {watch.ElapsedMilliseconds} ms on the UI thread");
        }
        finally { workspace.Shutdown(); }
    }
}
