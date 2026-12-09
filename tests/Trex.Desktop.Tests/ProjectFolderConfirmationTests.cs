using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The folder picker turns a folder into a project, and everything the agents do afterwards happens in it. The tester's
/// report and the earlier fix both rest on a confirmation that shows the exact path, and until now nothing could drive
/// it: the native folder dialog cannot be reached from a test. The picker now sits behind MainWindow.ProjectFolderPicker,
/// so the confirmation is exercised end to end instead of being trusted because the code path looks right.
/// </summary>
public sealed class ProjectFolderConfirmationTests
{
    [AvaloniaFact]
    public async Task The_confirmation_shows_the_exact_path_and_nothing_is_created_until_it_is_confirmed()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-folder-confirm-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var folder = Directory.CreateDirectory(Path.Combine(root, "Drawings - Tower B")).FullName;
        var workspace = new Workspace(core);
        var main = new MainWindow(workspace);
        main.Show();
        try
        {
            main.ProjectFolderPicker = _ => Task.FromResult<string?>(folder);
            var picking = main.PickProjectAsync();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            if (Environment.GetEnvironmentVariable("TREX_VISUAL_OUTPUT") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                using var frame = main.CaptureRenderedFrame();
                frame?.Save(Path.Combine(output, "finding25-folder-confirmation-900.png"), PngBitmapEncoderOptions.Default);
            }
            var shown = main.Dialogs.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(shown, text => text.Contains(Trex.Core.Runtime.Redactor.RedactPaths(folder), StringComparison.Ordinal));
            // Nothing has been created yet: the folder becomes a project only when the person says yes.
            Assert.Null(workspace.Project);
            Assert.Empty(core.SettingsStore.AllProjects());

            var create = main.Dialogs.GetLogicalDescendants().OfType<Button>()
                .First(item => AutomationProperties.GetName(item) == "Create project");
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            await picking;

            Assert.NotNull(workspace.Project);
            Assert.Equal(folder, workspace.Project!.Path);

            // Cancel leaves nothing behind: the same picker, the same folder, and no project created.
            var other = Directory.CreateDirectory(Path.Combine(root, "Not this one")).FullName;
            main.ProjectFolderPicker = _ => Task.FromResult<string?>(other);
            var cancelled = main.PickProjectAsync();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var keep = main.Dialogs.GetLogicalDescendants().OfType<Button>()
                .First(item => AutomationProperties.GetName(item) == "Cancel");
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            await cancelled;
            Assert.DoesNotContain(core.SettingsStore.AllProjects(), profile => profile.Path == other);
            Assert.Equal(folder, workspace.Project!.Path);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
