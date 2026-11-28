using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexPanelsExperienceTests
{
    [AvaloniaFact]
    public void Operation_details_live_inside_one_selected_row_and_collapse_without_losing_rows()
    {
        using var fixture = new Fixture();
        var view = new RuntimeActivityView(fixture.Main, showNavigation: false);
        fixture.Main.Content = view; fixture.Main.Show(); fixture.Main.UpdateLayout();
        fixture.Workspace.SelectRuntimeEvent(fixture.Command.Id); fixture.Main.UpdateLayout();
        var detail = Assert.Single(view.GetVisualDescendants().OfType<UserControl>(), control => control.GetType().Name == "RuntimeDetailsView");
        Assert.Contains(detail.GetVisualAncestors(), item => item is ListBoxItem);
        Assert.DoesNotContain(detail.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("card"));
        var commandRow = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Inspect Run source checks");
        commandRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Main.UpdateLayout();
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<UserControl>(), control => control.GetType().Name == "RuntimeDetailsView");
        fixture.Workspace.SelectRuntimeEvent(fixture.File.Id); fixture.Main.UpdateLayout();
        Assert.Single(view.GetVisualDescendants().OfType<UserControl>(), control => control.GetType().Name == "RuntimeDetailsView");
        Assert.Contains(view.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Preview recorded file");
        fixture.Workspace.SelectRuntimeEvent(fixture.Browser.Id); fixture.Main.UpdateLayout();
        Assert.Single(view.GetVisualDescendants().OfType<UserControl>(), control => control.GetType().Name == "RuntimeDetailsView");
        Assert.Contains(view.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Inspect recorded page");
    }

    [AvaloniaFact]
    public void Peer_expansion_keeps_nested_diagnostics_accessible()
    {
        var nested = new Expander { Header = "Technical diagnostics", Content = "Recorded evidence" };
        var first = new Expander { Header = "First", Content = nested };
        var second = new Expander { Header = "Second", Content = "Other evidence" };
        var root = InlineDisclosure.OneAtATime(new StackPanel { Children = { first, second } });
        first.IsExpanded = true; nested.IsExpanded = true;
        Assert.True(first.IsExpanded); Assert.True(nested.IsExpanded);
        second.IsExpanded = true; Assert.False(first.IsExpanded); Assert.True(second.IsExpanded);
    }

    [AvaloniaFact]
    public async Task Capture_actual_panels_and_scoped_permission_controls_when_requested()
    {
        var output = Environment.GetEnvironmentVariable("TREX_PANELS_VISUAL_OUTPUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var theme = Application.Current!.RequestedThemeVariant;
        using var fixture = new Fixture();
        var main = fixture.Main; var workspace = fixture.Workspace;
        main.Show();
        try
        {
            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var width in new[] { 900, 1280 })
            {
                Application.Current.RequestedThemeVariant = variant; main.Width = width; main.Height = 900;
                main.Navigate("home"); main.ShowSurface(WorkspaceSurface.Activity);
                workspace.SelectRuntimeEvent(fixture.Command.Id); Capture("activity-command");
                workspace.SelectRuntimeEvent(fixture.File.Id); Capture("activity-file");
                workspace.SelectRuntimeEvent(fixture.Browser.Id); Capture("activity-browser");
                main.ShowSurface(WorkspaceSurface.Graph); workspace.SelectRuntimeEvent(fixture.Command.Id); main.UpdateLayout();
                var graphNode = main.WorkspacePanel.GetVisualDescendants().OfType<Button>().First(button => button.DataContext?.GetType().Name == "AgentGraphNode");
                if (!main.WorkspacePanel.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Close details"))
                    graphNode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                main.UpdateLayout();
                Assert.Contains(main.WorkspacePanel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close details");
                Capture("graph-inline");
                main.SetPanelOpen(false); main.Navigate("connections"); await Task.Delay(250); main.UpdateLayout();
                var toolDetails = main.GetVisualDescendants().OfType<Expander>().First(item => Equals(item.Header, "Details"));
                toolDetails.IsExpanded = true; Capture("tools-inline");
                main.Navigate("memory");
                for (var attempt = 0; attempt < 30 && !main.GetVisualDescendants().OfType<Button>().Any(button => (AutomationProperties.GetName(button) ?? "").Contains("Prefer measured performance")); attempt++)
                { await Task.Delay(100); main.UpdateLayout(); }
                var record = main.GetVisualDescendants().OfType<Button>().First(button => (AutomationProperties.GetName(button) ?? "").Contains("Prefer measured performance"));
                var existingClose = main.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == "Close memory details");
                existingClose?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
                Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close memory details");
                record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
                Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close memory details");
                record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); main.UpdateLayout();
                Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Decision \u00b7 Needs verification");
                Capture("memory-inline");
                main.Navigate("home"); main.ShowSurface(WorkspaceSurface.Activity);
                var pending = workspace.RequestApprovalAsync(new("Allow local source checks?", "Run project tests and inspect their output. Synthetic offline fixture; no command is executed.", ["Engineer"]) { Capability = "task-access:commands;", Provider = "codex:review-profile", TaskId = "source-checks" }, default);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                var scope = main.GetVisualDescendants().OfType<ComboBox>().First(item => AutomationProperties.GetName(item) == "Approval scope");
                scope.SelectedIndex = 3; Capture("permission-project");
                scope.SelectedIndex = 4; Capture("permission-provider");
                workspace.ResolveApproval(Assert.Single(workspace.PendingApprovals).Id, ApprovalScope.Project); await pending;
                var savedHost = new Window { Width = 640, Height = 480, Content = new Border { Padding = new Thickness(20), Child = new ScrollViewer { Content = PermissionsView.Saved(workspace) } } };
                savedHost.Show(); savedHost.UpdateLayout();
                try
                {
                    using var savedFrame = savedHost.CaptureRenderedFrame(); Assert.NotNull(savedFrame);
                    savedFrame.Save(Path.Combine(output, "permission-management-" + variant + "-" + width + ".png"), PngBitmapEncoderOptions.Default);
                }
                finally { savedHost.Close(); }
                foreach (var grant in workspace.ScopedApprovals.ToArray()) workspace.RevokeApproval(grant.Id);
                void Capture(string name)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                    using var frame = main.CaptureRenderedFrame(); Assert.NotNull(frame);
                    frame.Save(Path.Combine(output, name + "-" + variant + "-" + width + ".png"), PngBitmapEncoderOptions.Default);
                }
            }
        }
        finally { Application.Current.RequestedThemeVariant = theme; }
    }

    private sealed class Fixture : IDisposable
    {
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public RuntimeEvent Command { get; }
        public RuntimeEvent File { get; }
        public RuntimeEvent Browser { get; }
        public Fixture()
        {
            var root = Path.Combine(Path.GetTempPath(), "trex-panels-" + Guid.NewGuid().ToString("N"));
            var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
            var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
            core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
            core.Memory.Record(MemoryGrant.User(core.Memory.Project(project).Id), new() { Content = "Prefer measured performance before optimizing source.", Kind = MemoryKind.Decision, Source = new("user", "offline-fixture", "Synthetic design review") });
            Workspace = new Workspace(core, project); Main = new MainWindow(Workspace) { Width = 1280, Height = 900 };
            var session = new Session { Project = project, Title = "Inspect project performance", Request = "Review measured source checks. Synthetic offline fixture; no AI ran.", Status = SessionStatus.Complete };
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Engineer", RunId = "fixture-run", Title = "Inspect source", Provider = "Offline fixture", Source = RuntimeEventSource.Synthetic });
            Command = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.CommandCompleted, Agent = "Engineer", RunId = "fixture-run", Title = "Run source checks", Command = "dotnet test --no-restore", WorkingDirectory = "project", Stdout = "Offline fixture: 24 checks passed.", Stderr = "", ExitCode = 0, Seconds = 2.4, Source = RuntimeEventSource.Synthetic });
            File = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Agent = "Engineer", Title = "Read rendering source", Path = "src/render.cs", Detail = "Read source before proposing a change.", State = "Completed", Source = RuntimeEventSource.Synthetic });
            Browser = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolCompleted, Agent = "Engineer", Title = "Inspect preview page", Url = "http://localhost:4173/", Detail = "Offline fixture: URL recorded. No screenshot was supplied.", Seconds = 0.8, State = "Recorded", Source = RuntimeEventSource.Synthetic });
            Workspace.ShowSession(session);
        }
        public void Dispose() { Main.Close(); Workspace.Shutdown(); }
    }
}
