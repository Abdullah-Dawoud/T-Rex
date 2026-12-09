using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester scrolled the Permissions window with the pointer over a saved approval's scope: four wheel notches took the scope from project to
/// ask_every_time and wrote it, with no Done press and no trace in the log. The same gesture the other way handed out a project-wide approval nobody
/// asked for. The scope now changes only when the person presses Done, and that change leaves a line.
/// </summary>
public sealed class SavedApprovalWheelTests
{
    [AvaloniaFact]
    public void A_saved_approval_scope_changes_only_on_done_never_on_the_wheel_or_a_stray_selection()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-saved-wheel-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            core.Settings.Approvals.Saved.Add(new ScopedApproval
            {
                Project = project, Capability = "write-project", Label = "Project file changes", Scope = ApprovalScope.Project,
            });
            core.SaveSettings(core.Settings);

            var view = PermissionsView.Saved(workspace);
            var window = new Window { Width = 900, Height = 700, Content = new ScrollViewer { Content = view } };
            window.Show();
            window.UpdateLayout();
            var picker = Assert.Single(view.GetLogicalDescendants().OfType<ComboBox>());
            var done = Assert.Single(view.GetLogicalDescendants().OfType<Button>().Where(b => AutomationProperties.GetName(b) == "Done"));
            Assert.Equal(0, picker.SelectedIndex);
            Assert.False(done.IsEnabled);

            // The wheel, routed through the window's input manager with the pointer resting on the dropdown: four notches, nothing written.
            var over = picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), window);
            Assert.NotNull(over);
            window.MouseMove(over!.Value);
            for (var notch = 0; notch < 4; notch++) window.MouseWheel(over.Value, new Vector(0, -1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, picker.SelectedIndex);
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            Assert.False(done.IsEnabled);

            // A value landing in the list is still not the change: the saved permission is untouched until Done, and the row says so.
            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(done.IsEnabled);
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            var logFile = core.Log.CurrentFile;
            Assert.DoesNotContain("approval_scope_changed", File.Exists(logFile) ? File.ReadAllText(logFile) : "");

            // Cancel is the way out that keeps the saved permission: the picker goes back to it and Done goes quiet again.
            var cancel = Assert.Single(view.GetLogicalDescendants().OfType<Button>().Where(b => AutomationProperties.GetName(b) == "Cancel"));
            cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, picker.SelectedIndex);
            Assert.False(done.IsEnabled);
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);

            // Done commits it, and leaves the line.
            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ApprovalScope.AskEveryTime, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            Assert.Contains("approval_scope_changed", File.ReadAllText(core.Log.CurrentFile));
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
