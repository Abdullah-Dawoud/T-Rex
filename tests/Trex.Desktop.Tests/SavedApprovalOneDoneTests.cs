using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// In the Permissions window the tester found two Done buttons with opposite meanings: the small one inside the saved approval's row committed the
/// change, and the big one at the bottom of the window, the one on screen, threw it away. A person changed the picker, saw no warning above the fold,
/// and the first Done in front of them discarded their change. There is one Done now: the bottom one, and it applies what the row recorded.
/// </summary>
public sealed class SavedApprovalOneDoneTests
{
    private static (TrexCore Core, Workspace Workspace, string Root) Fixture(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-one-done-" + name + "-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        core.Settings.Approvals.Saved.Add(new ScopedApproval
        {
            Project = project, Capability = "write-project", Label = "Project file changes", Scope = ApprovalScope.Project,
        });
        core.SaveSettings(core.Settings);
        return (core, workspace, root);
    }

    private static ComboBox Picker(Control view) => Assert.Single(view.GetLogicalDescendants().OfType<ComboBox>());

    private static IEnumerable<Button> Named(Control view, string name) =>
        view.GetLogicalDescendants().OfType<Button>().Where(button => AutomationProperties.GetName(button) == name);

    [AvaloniaFact]
    public void Inside_the_window_the_only_Done_is_the_one_at_the_bottom_and_the_row_records_what_it_would_change()
    {
        var (core, workspace, root) = Fixture("dialog");
        try
        {
            var pending = new Dictionary<string, (ApprovalScope From, ApprovalScope To, string Project)>(StringComparer.Ordinal);
            var view = PermissionsView.Saved(workspace, commitOnDone: true, pending);
            var window = new Window { Width = 900, Height = 700, Content = new ScrollViewer { Content = view } };
            window.Show();
            window.UpdateLayout();

            // The row draws no Done of its own, so the only Done a person can press is the window's.
            Assert.Empty(Named(view, "Done"));
            var picker = Picker(view);
            Assert.Equal(0, picker.SelectedIndex);

            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();

            // Nothing is written, the change is recorded for the window's Done, and the heading says which value is saved and which is not.
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            var change = Assert.Single(pending);
            Assert.Equal(ApprovalScope.AskEveryTime, change.Value.To);
            var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text.Contains("not saved yet", StringComparison.Ordinal) && text.Contains("Ask every time", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("The Done at the bottom of this window applies it", StringComparison.Ordinal));
            Assert.DoesNotContain("approval_scope_changed", File.Exists(core.Log.CurrentFile) ? File.ReadAllText(core.Log.CurrentFile) : "");

            // Cancel is the way out that keeps the saved permission, and it clears what the window's Done would have applied.
            Named(view, "Cancel").Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(pending);
            Assert.Equal(0, Picker(view).SelectedIndex);
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [AvaloniaFact]
    public async Task The_window_Done_applies_the_change_the_row_recorded()
    {
        var (core, workspace, root) = Fixture("window");
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var show = PermissionsView.ShowAsync(main);
            for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

            // One Done in the whole window: the one at the bottom.
            var done = Assert.Single(main.Dialogs.GetLogicalDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Done"));
            var picker = Assert.Single(main.Dialogs.GetLogicalDescendants().OfType<ComboBox>());
            picker.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ApprovalScope.Project, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);

            done.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await show.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ApprovalScope.AskEveryTime, Assert.Single(core.SettingsStore.Load().Approvals.Saved).Scope);
            Assert.Contains("approval_scope_changed", File.ReadAllText(core.Log.CurrentFile));
        }
        finally
        {
            main.Close(); workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [AvaloniaFact]
    public void On_a_page_with_no_window_Done_the_row_keeps_one_and_it_commits()
    {
        var (core, workspace, root) = Fixture("inline");
        try
        {
            var view = PermissionsView.Saved(workspace);
            var window = new Window { Width = 900, Height = 700, Content = new ScrollViewer { Content = view } };
            window.Show();
            window.UpdateLayout();
            var done = Assert.Single(Named(view, "Done"));
            Assert.False(done.IsEnabled);
            Picker(view).SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(done.IsEnabled);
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
