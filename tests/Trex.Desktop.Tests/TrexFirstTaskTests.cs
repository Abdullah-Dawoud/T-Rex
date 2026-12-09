using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexFirstTaskTests
{
    [AvaloniaFact]
    public void Opened_home_accepts_typing_immediately_without_an_initial_click()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-home-focus-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace); main.Show(); main.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        try
        {
            var composer = Assert.Single(main.GetVisualDescendants().OfType<TextBox>(), box => Avalonia.Automation.AutomationProperties.GetName(box) == "Request");
            Assert.Same(composer, main.FocusManager!.GetFocusedElement());
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void First_task_prepares_a_safe_draft_without_submitting_or_requiring_tool_setup()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-first-task-" + Guid.NewGuid().ToString("N"))));
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace); main.Show(); main.UpdateLayout();
        try
        {
            // The shortcut lives on the last setup step, so the welcome step's only way in is "Get started".
            Click(main, "Get started");
            for (var step = 0; step < 3; step++) Click(main, "Skip this step");
            Click(main, "Start with a first task");
            Assert.True(core.Settings.FirstRunComplete);
            Assert.Null(workspace.Engine);
            Assert.Contains("Don't change any files", workspace.DraftFor(workspace.ComposerChatId));
            Assert.Contains(main.GetVisualDescendants().OfType<TextBox>(), box => box.Text == workspace.DraftFor(workspace.ComposerChatId));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private static void Click(MainWindow main, string label)
    {
        var button = Assert.Single(main.GetVisualDescendants().OfType<Button>(), item => item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        main.UpdateLayout();
    }
}
