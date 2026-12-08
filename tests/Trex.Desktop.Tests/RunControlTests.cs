using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Spec item 5: Pause and Resume existed on the workspace and no control reached them.</summary>
public sealed class RunControlTests
{
    [AvaloniaFact]
    public void The_workspace_panel_carries_the_run_control_and_it_stays_idle_with_no_request()
    {
        var core = new Trex.Core.TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-run-control-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            var control = main.WorkspacePanel.RunControl;

            Assert.False(control.IsVisible); // nothing is running, so the control is not offered
            Assert.Equal("Pause the running request", AutomationProperties.GetName(control));

            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(workspace.IsRunning); // a click with no request never starts one
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
