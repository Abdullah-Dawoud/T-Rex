using System.Reflection;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 18: opening a second project from the list spawned a whole second window and left the first window on
/// the old project, with no warning. Opening a project now switches this window in place; a second window is a
/// separate, explicit choice.
/// </summary>
public sealed class SwitchProjectInPlaceTests
{
    [AvaloniaFact]
    public void Opening_a_second_project_switches_the_same_window()
    {
        var root = Path.Combine(Path.GetTempPath(), "switch-project-" + Guid.NewGuid().ToString("N"));
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, first);
        var main = new MainWindow(workspace);
        try
        {
            workspace.OpenProject(second);
            Assert.Equal(second, workspace.Project?.Path);
            Assert.Same(main, workspace.Ui);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_project_row_offers_a_new_window_as_a_second_choice()
    {
        var root = Path.Combine(Path.GetTempPath(), "switch-project-row-" + Guid.NewGuid().ToString("N"));
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, first);
        var main = new MainWindow(workspace);
        try
        {
            var page = new ProjectsPage(main);
            var detail = (Control)typeof(ProjectsPage).GetMethod("Detail", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, [core.SettingsStore.LoadProject(second)])!;
            var labels = detail.GetLogicalDescendants().OfType<Button>().Select(AutomationProperties.GetName)
                .Concat(detail.GetLogicalDescendants().OfType<Button>().Select(button => (button.Content as TextBlock)?.Text ?? (button.Content as Panel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? ""))
                .ToArray();
            Assert.Contains("Open project", labels);
            Assert.Contains("Open in a new window", labels);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
