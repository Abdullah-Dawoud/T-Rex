using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>The Activity surface is built once, as the runtime activity view, and it is the one shown.</summary>
public sealed class SingleActivitySurfaceTests
{
    [AvaloniaFact]
    public void The_Activity_surface_is_the_runtime_view_in_the_visual_tree()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-activity-surface-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        var panel = new WorkspacePanel(main);
        var host = new Window { Width = 900, Height = 700, Content = panel };
        host.Show();
        try
        {
            panel.Select(WorkspaceSurface.Activity);
            host.UpdateLayout();
            Assert.Single(panel.GetVisualDescendants().OfType<RuntimeActivityView>(), view => view.IsEffectivelyVisible);
            Assert.DoesNotContain(typeof(WorkspacePanel).Assembly.GetTypes(), type => type.Name == "ActivityPanel");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
