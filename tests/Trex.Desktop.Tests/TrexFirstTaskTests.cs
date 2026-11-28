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
            var start = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Start with a first task"));
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
            Assert.True(core.Settings.FirstRunComplete);
            Assert.Null(workspace.Engine);
            Assert.Contains("Do not change files", workspace.State.DraftRequest);
            Assert.Contains(main.GetVisualDescendants().OfType<TextBox>(), box => box.Text == workspace.State.DraftRequest);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
