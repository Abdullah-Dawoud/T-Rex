using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 169: detaching a surface that shares its control with others labelled
/// every placeholder and the window with the one surface that was clicked, so
/// Memory read "Agents is in its own window".
/// </summary>
public sealed class DetachedLabelTests
{
    [Fact]
    public void A_surface_with_its_own_control_keeps_its_name()
    {
        var (title, heading) = WorkspacePanel.DetachedLabels([WorkspaceSurface.Terminal]);
        Assert.Equal("Terminal", title);
        Assert.Equal("Terminal is in its own window", heading);
    }

    [Fact]
    public void A_shared_control_names_every_surface_that_uses_it()
    {
        var (title, heading) = WorkspacePanel.DetachedLabels([WorkspaceSurface.Activity, WorkspaceSurface.Agents, WorkspaceSurface.Memory]);
        Assert.Equal("Activity, Agents and Memory", title);
        Assert.Equal("Activity, Agents and Memory are in their own window", heading);
    }

    [AvaloniaFact]
    public void Opening_another_surface_of_a_detached_control_reads_correctly()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-detach-label-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var panel = main.GetVisualDescendants().OfType<WorkspacePanel>().Single();
            panel.Detach(WorkspaceSurface.Agents);
            var detached = Assert.Single(main.OwnedWindows);
            Assert.Contains("Memory", detached.Title);
            Assert.Contains("Activity", detached.Title);

            main.SetPanelOpen(true);
            panel.Select(WorkspaceSurface.Memory);
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            var texts = panel.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.Contains(texts, text => text.EndsWith("are in their own window", StringComparison.Ordinal) && text.Contains("Memory") && text.Contains("Agents"));
            Assert.DoesNotContain("Agents is in its own window", texts);
            detached.Close();
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
