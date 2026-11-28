using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
    public void The_composer_keeps_its_toolbar_Send_and_Dictate_and_has_no_conversation_actions_chevron()
    {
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
            Assert.Contains("Attach files and options", names);
            Assert.DoesNotContain("Conversation actions", names);
        }
        finally { main.Close(); workspace.Shutdown(); }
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
