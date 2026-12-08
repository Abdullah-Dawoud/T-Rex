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
/// Finding 17: a project whose folder was deleted or moved offered only "Open project", which answered with a toast,
/// so the user's only exit was deleting the project and rebuilding its settings.
/// </summary>
public sealed class MissingProjectFolderTests
{
    [AvaloniaFact]
    public void A_project_whose_folder_is_gone_offers_to_find_it_again()
    {
        var root = Path.Combine(Path.GetTempPath(), "missing-folder-" + Guid.NewGuid().ToString("N"));
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            var profile = core.SettingsStore.LoadProject(project);
            Directory.Delete(project, true);
            var page = new ProjectsPage(main);
            var detail = (Control)typeof(ProjectsPage).GetMethod("Detail", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, [profile])!;
            var labels = Labels(detail);
            Assert.Contains("Find this folder again...", labels);
            Assert.DoesNotContain("Open project", labels);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void Pointing_a_project_at_its_new_folder_keeps_every_setting()
    {
        var root = Path.Combine(Path.GetTempPath(), "repoint-folder-" + Guid.NewGuid().ToString("N"));
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var moved = Path.Combine(root, "project-moved");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        try
        {
            var profile = core.SettingsStore.LoadProject(project);
            profile.Instructions = "Use British English.";
            core.SettingsStore.SaveProject(profile);
            Directory.Move(project, moved);

            Assert.True(workspace.RepointProject(profile, moved));
            Assert.Equal(moved, workspace.Project?.Path);
            Assert.Equal("Use British English.", core.SettingsStore.LoadProject(moved).Instructions);
            Assert.DoesNotContain(core.SettingsStore.AllProjects(), item => item.Path == project);
            Assert.False(workspace.RepointProject(profile, Path.Combine(root, "nowhere")));
        }
        finally { workspace.Shutdown(); }
    }

    private static string[] Labels(Control root) => root.GetLogicalDescendants().OfType<Button>()
        .Select(button => AutomationProperties.GetName(button) is { Length: > 0 } name ? name
            : (button.Content as TextBlock)?.Text ?? (button.Content as Panel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "")
        .ToArray();
}
