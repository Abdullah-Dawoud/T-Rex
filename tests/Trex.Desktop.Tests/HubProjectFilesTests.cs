using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 164: the Tools hub listed the project folder on the UI thread with no
/// catch, so a slow share froze the window and an unreadable folder threw out
/// of a click handler with the page half built.
/// </summary>
public sealed class HubProjectFilesTests
{
    [Fact]
    public void An_unreadable_folder_gives_no_files_and_a_message()
    {
        var folder = Directory.CreateTempSubdirectory("trex-hub-files-").FullName;
        try
        {
            foreach (Exception error in new Exception[] { new UnauthorizedAccessException(), new IOException(), new System.Security.SecurityException() })
            {
                var (files, problem) = ConnectionsPage.ReadProjectFiles(folder, _ => throw error);
                Assert.Empty(files);
                Assert.Equal(ConnectionsPage.ProjectFilesProblemText, problem);
            }
            File.WriteAllText(Path.Combine(folder, "package.json"), "{}");
            var read = ConnectionsPage.ReadProjectFiles(folder, Directory.EnumerateFiles);
            Assert.Equal(["package.json"], read.Files);
            Assert.Equal("", read.Problem);
            Assert.Empty(ConnectionsPage.ReadProjectFiles(Path.Combine(folder, "missing"), Directory.EnumerateFiles).Files);
        }
        finally { Directory.Delete(folder, true); }
    }

    [AvaloniaFact]
    public async Task The_hub_reads_the_project_folder_off_the_ui_thread()
    {
        var root = Directory.CreateTempSubdirectory("trex-hub-project-").FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        File.WriteAllText(Path.Combine(project, "package.json"), "{}");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<ConnectionsPage>("connections");
            _ = page.View;
            var load = page.ProjectFilesLoad;
            Assert.False(load.IsCompleted && load == Task.CompletedTask);
            await load;
            Dispatcher.UIThread.RunJobs();
            // The page is fully built and shows no problem for a readable folder.
            // 84ee58d23 (surfaces lane, "Sidebar and Tools: the highlight follows the page, and a count is stated once") states the
            // count only when the list is cut short, so a folder that fits says nothing rather than "3 shown". The page being
            // built is what this asserts, and no problem for a readable folder is what it asserts next.
            Assert.NotEmpty(page.View.GetLogicalDescendants().OfType<TextBlock>());
            Assert.DoesNotContain(page.View.GetLogicalDescendants().OfType<TextBlock>(), block => block.IsVisible && (block.Text ?? "").EndsWith(" shown", StringComparison.Ordinal));
            Assert.DoesNotContain(page.View.GetLogicalDescendants().OfType<TextBlock>(), block => block.IsVisible && block.Text == ConnectionsPage.ProjectFilesProblemText);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
