using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexResetTests
{
    private const string Answer = "Project review is ready. Open Changes to inspect the files, or Activity to review the evidence.";

    /// <summary>Finished work folds Activity away behind an arrow; tests that inspect it open it first.</summary>
    private static void ShowActivity(MainWindow main)
    {
        if (main.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Show activity") is { } toggle)
        {
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
        }
    }

    [AvaloniaFact]
    public void Selected_Home_step_keeps_keyboard_focus_during_updates_and_failed_outcome_stays_failed()
    {
        WithWindow((main, workspace) =>
        {
            var session = Fixture(); workspace.ShowSession(session); main.Show(); main.UpdateLayout();
            ShowActivity(main);
            var live = main.GetVisualDescendants().OfType<HomeLiveView>().Single();
            // Detailed steps are open by default now; toggling would hide the rows this test focuses.
            if (!live.DetailsOpen) live.ToggleDetails(); Assert.True(live.DetailsOpen); main.UpdateLayout();
            var row = live.GetVisualDescendants().OfType<Button>().First(button => button.Tag is string);
            row.Focus(); Assert.True(row.IsFocused);
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ToolStarted, Title = "Inspect project settings", Source = RuntimeEventSource.Synthetic });
            live.Refresh(); main.UpdateLayout(); Assert.True(row.IsFocused);
            Assert.Contains(live.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button, row));
            var failed = new RuntimeEvent { Kind = RuntimeEventKind.TaskCompleted, State = "Failed", Title = Answer };
            var title = Assert.Single(ActivityProjection.Build([failed])).Title;
            Assert.Contains("Not finished", title); Assert.DoesNotContain(Answer, title);
        });
    }

    [AvaloniaFact]
    public void Pointer_and_keyboard_open_graph_select_evidence_pan_and_preserve_draft()
    {
        WithWindow((main, workspace) =>
        {
            workspace.ShowSession(Fixture()); main.Navigate("home"); main.Show(); main.UpdateLayout();
            ShowActivity(main);
            var composer = main.GetVisualDescendants().OfType<TextBox>().Single(box => Avalonia.Automation.AutomationProperties.GetName(box) == "Request");
            composer.Focus(); main.KeyTextInput("Unsent review draft · مراجعة");
            main.ShowSurface(WorkspaceSurface.Graph); main.UpdateLayout();
            var expand = main.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand");
            Click(main, expand);
            var graph = main.OwnedWindows.Single(); graph.Width = 720; graph.UpdateLayout();
            try
            {
                var canvas = Assert.Single(graph.GetVisualDescendants().OfType<NexusCanvas>());
                canvas.Focus(); var before = canvas.Zoom; Press(graph, Key.OemMinus); Assert.True(canvas.Zoom < before);
                Press(graph, Key.Right); graph.UpdateLayout();
                var nexus = Assert.IsType<NexusGraphView>(graph.Content);
                var file = nexus.Snapshot.Entities.First(n => n.EvidenceText.Contains("FileRead"));
                Assert.True(nexus.Select(file.Id)); Assert.False(string.IsNullOrWhiteSpace(workspace.SelectedRuntimeEventId));
                Assert.Equal("Unsent review draft · مراجعة", composer.Text);
            }
            finally { graph.Close(); }
        });

        static void Click(Window host, Control control)
        {
            host.UpdateLayout(); var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left); host.UpdateLayout();
        }
        static void Press(Window host, Key key)
        { host.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null); host.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null); }
    }

    [AvaloniaFact]
    public void Prepare_isolated_native_review_when_explicitly_requested()
    {
        var home = Environment.GetEnvironmentVariable("TREX_RESET_REVIEW_HOME");
        if (string.IsNullOrWhiteSpace(home)) return;
        Assert.EndsWith(Path.Combine(".tmp", "trex-reset-review", "home"), Path.GetFullPath(home));
        var core = new TrexCore(PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["codex", "claude-code"]; core.Settings.WorkspacePanelOpen = true;
        core.SaveSettings(core.Settings);
        var session = Fixture(); session.Id = "reset-native-review"; session.Projectless = true;
        session.Title = "Synthetic experience review";
        core.Sessions.Save(session);
        var workspace = new Workspace(core, null);
        try { workspace.ShowSession(session); workspace.SaveState(); }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Home_details_are_semantic_rows_and_never_an_accordion_wall()
    {
        WithWindow((main, workspace) =>
        {
            workspace.ShowSession(Fixture()); main.Navigate("home"); main.Show(); main.UpdateLayout();
            var live = main.GetVisualDescendants().OfType<HomeLiveView>().Single();
            live.ToggleDetails(); main.UpdateLayout();
            Assert.Empty(live.GetVisualDescendants().OfType<Expander>());
            Assert.DoesNotContain(live.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Exit ") == true);
        });
    }

    [AvaloniaFact]
    public void Activity_defaults_to_simple_and_final_result_is_a_reference()
    {
        WithWindow((main, workspace) =>
        {
            workspace.ShowSession(Fixture());
            var runtime = new RuntimeActivityView(main, showNavigation: false);
            main.Content = runtime; main.Show(); main.UpdateLayout();
            Assert.Equal(ActivityDisclosure.Simple, runtime.Disclosure);
            workspace.SelectRuntimeEvent("final"); main.UpdateLayout();
            Assert.DoesNotContain(runtime.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(Answer) == true);
            Assert.DoesNotContain(runtime.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text?.Contains(Answer) == true);
        });
    }

    [AvaloniaFact]
    public void Graph_overview_never_repeats_answer_and_expands_to_dedicated_canvas()
    {
        var events = RuntimeEvents.Snapshot(Fixture());
        var graph = RuntimeGraph.Build(events, _ => { }, "", overview: true);
        var host = new Window { Width = 420, Height = 700, Content = graph }; host.Show(); host.UpdateLayout();
        try
        {
            Assert.DoesNotContain(graph.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(Answer) == true);
            Assert.Contains(graph.GetVisualDescendants().OfType<Button>(), button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand");
            Assert.Empty(graph.GetVisualDescendants().OfType<Slider>());
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void Reset_screenshot_and_interaction_matrix()
    {
        var output = Environment.GetEnvironmentVariable("TREX_RESET_VISUAL_OUTPUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        WithWindow((main, workspace) =>
        {
            main.Width = 1280; main.Height = 850; main.Navigate("home"); main.Show();
            Capture(main, "home-idle"); workspace.ShowSession(Fixture()); Capture(main, "home-completed");
            foreach (var surface in new[] { WorkspaceSurface.Activity, WorkspaceSurface.Graph, WorkspaceSurface.Terminal, WorkspaceSurface.Usage })
            {
                main.ShowSurface(surface); Capture(main, surface.ToString().ToLowerInvariant());
                if (surface == WorkspaceSurface.Graph)
                {
                    var expand = main.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand");
                    expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var graphWindow = main.OwnedWindows.Single(window => window.Title == "Nexus · T-Rex");
                    Capture(graphWindow, "graph-expanded"); graphWindow.Close();
                }
            }
            main.SetPanelOpen(false); main.Navigate("connections"); Capture(main, "tools"); main.Navigate("home");
            main.Width = 900; main.Height = 700; Capture(main, "narrow-laptop");

            void Capture(Window host, string name)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); host.InvalidateMeasure(); host.UpdateLayout();
                using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
            }
        });
    }

    private static void WithWindow(Action<MainWindow, Workspace> action)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-reset-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1280, Height = 850 };
        try { action(main, workspace); } finally { main.Close(); workspace.Shutdown(); }
    }

    private static Session Fixture()
    {
        var session = new Session { Title = "Review this project", Request = "Inspect project and verify changes. مراجعة المشروع", Status = SessionStatus.Complete,
            Mode = "ask", Outcome = new Outcome { Headline = "Review complete", Reason = Answer } };
        for (var index = 0; index < 12; index++)
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Agent = "Codex", Source = RuntimeEventSource.Synthetic, Path = "src/File" + index + ".cs", RunId = "review" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.TestCompleted, Agent = "Codex", Source = RuntimeEventSource.Synthetic, Title = "Tests reported complete", ExitCode = 0, RunId = "review" });
        RuntimeEvents.Append(session, new() { Id = "final", Kind = RuntimeEventKind.TaskCompleted, State = "Complete", Agent = "Codex", Source = RuntimeEventSource.Synthetic, Title = Answer, Detail = Answer, RunId = "review" });
        return session;
    }
}
