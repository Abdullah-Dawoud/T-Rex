using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexCollaborationVisualTests
{
    [AvaloniaFact]
    public void Render_collaboration_matrix_when_requested()
    {
        var output = Environment.GetEnvironmentVariable("TREX_COLLABORATION_IMAGES");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var reviewHome = Environment.GetEnvironmentVariable("TREX_COLLABORATION_HOME");
        if (reviewHome is not null) Assert.EndsWith(Path.Combine(".tmp", "trex-collaboration-review", "home"), Path.GetFullPath(reviewHome));
        var core = new TrexCore(PlatformFactory.Create(reviewHome ?? Path.Combine(Path.GetTempPath(), "trex-visual-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        var previousTheme = Avalonia.Application.Current!.RequestedThemeVariant;
        var session = new Session { Id = "collaboration-demo", Request = "Review retry handling and verify the changes", Mode = "ask", Status = SessionStatus.CompleteWithFallback,
            Outcome = new() { Reason = "Retry handling is ready for review. The engineer inspected the source and the reviewer checked the result. Open Changes to inspect the patch.", Seconds = 117, ElapsedSource = "Monotonic request" } };
        session.Tasks.Add(new() { Id = "inspect", Title = "Inspect retry handling", Agent = "Engineer", State = TaskState.Done });
        session.Tasks.Add(new() { Id = "review", Title = "Verify retry behavior", Agent = "Reviewer", State = TaskState.Done, Dependencies = ["inspect"] });
        session.Runs.Add(new() { Agent = "Engineer", RunId = "engineer", TaskId = "inspect", Model = "Local fixture model", ModelReported = true, Seconds = 78, Purpose = "Inspect retry handling", Outcome = "Ok", Usage = new() { InputTokens = 14000, OutputTokens = 3500 } });
        session.Runs.Add(new() { Agent = "Reviewer", RunId = "reviewer", TaskId = "review", Seconds = 42, Purpose = "Verify retry behavior", Outcome = "Ok" });
        foreach (var row in new[] { ("Engineer", "engineer", "inspect"), ("Reviewer", "reviewer", "review") })
        {
            RuntimeEvents.Append(session, new() { Id = row.Item2 + "-start", Agent = row.Item1, RunId = row.Item2, TaskId = row.Item3, Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic, Title = "Inspect project source" });
            RuntimeEvents.Append(session, new() { Agent = row.Item1, RunId = row.Item2, TaskId = row.Item3, Kind = RuntimeEventKind.FileRead, Source = RuntimeEventSource.Synthetic, Path = "src/RetryPolicy.cs", Title = "Read retry source" });
            RuntimeEvents.Append(session, new() { Id = row.Item2 + "-end", Agent = row.Item1, RunId = row.Item2, TaskId = row.Item3, ParentId = row.Item2, Kind = RuntimeEventKind.AgentCompleted, Source = RuntimeEventSource.Synthetic, State = "Ok", Title = "Source review completed" });
        }
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.TaskCompleted, Source = RuntimeEventSource.Synthetic, State = "CompleteWithFallback" });
        try
        {
            main.Show(); workspace.ShowSession(session); main.Page<HomePage>("home").SetRequest("Keep this next-task draft · مراجعة");
            if (reviewHome is not null) { core.SaveSettings(core.Settings); core.Sessions.Save(session); workspace.SaveState(); }
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var width in new[] { 900, 1280 })
            {
                Avalonia.Application.Current.RequestedThemeVariant = theme; main.Width = width; main.SetPanelOpen(false); Capture(main, "home");
                foreach (var surface in new[] { WorkspaceSurface.Activity, WorkspaceSurface.Graph, WorkspaceSurface.Usage })
                {
                    workspace.SelectRuntimeEvent("");
                    main.ShowSurface(surface); Capture(main, surface.ToString().ToLowerInvariant());
                    if (surface != WorkspaceSurface.Graph) continue;
                    var expand = main.GetVisualDescendants().OfType<Button>().Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Expand graph");
                    expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var owned = Assert.Single(main.OwnedWindows); owned.Width = width; owned.Height = 850;
                    Capture(owned, "graph-expanded"); owned.Close();
                }
                main.ShowSurface(WorkspaceSurface.Activity); workspace.SelectRuntimeEvent("engineer-end"); Capture(main, "activity-selected");

                void Capture(Window host, string surface)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    using var frame = host.CaptureRenderedFrame(); VisualAssert.Rendered(host, frame, surface);
                    frame.Save(Path.Combine(output, $"{theme.Key}-{width}-{surface}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 100; i++) { AgentGraphProjection.Build(RuntimeEvents.Snapshot(session), session, false); TaskContributionProjection.Build(session); }
            timer.Stop(); File.WriteAllText(Path.Combine(output, "projection-performance.txt"), $"Synthetic two-agent session; 100 graph + summary projections: {timer.Elapsed.TotalMilliseconds:0.###} ms. No provider/model performance claim.");
        }
        finally { Avalonia.Application.Current.RequestedThemeVariant = previousTheme; main.Close(); workspace.Shutdown(); }
    }
}
