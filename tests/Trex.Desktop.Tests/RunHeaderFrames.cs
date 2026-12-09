using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for the run surface: the plan bar and the run header on a healthy run that is working. Rendered through the
/// headless renderer so a change to what those two lines say is judged from a picture, not from a description.
/// Skipped unless TREX_RUN_FRAMES_OUT is set.
/// </summary>
public sealed class RunHeaderFrames
{
    [AvaloniaFact]
    public void Render_run_header_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_RUN_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_RUN_FRAMES_LABEL") ?? "run";

        var root = Path.Combine(Path.GetTempPath(), "trex-run-frames-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "trex-demo");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        var session = Session();
        workspace.ShowSession(session);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var window = new Window { Width = 820, Height = 150, Background = Avalonia.Media.Brushes.Transparent };
                var bar = new LivePlanBar(id => id);
                bar.Refresh(session, running: true);
                var header = new LiveActivityHeader(workspace);
                // The state a healthy run is in: four of five steps done, a step running now, and the newest event one
                // second old. The quiet line is what the app said about that same run before the fix.
                header.Apply(true, false, SessionStatus.Running, "", "Create q4.txt", 5, TimeSpan.FromSeconds(68), TimeSpan.FromSeconds(1),
                    "OpenCode is working", "step 4 of 5", lastHeard: "Ran ls -la q3.txt", lastHeardAt: DateTimeOffset.Now.AddSeconds(-1));
                window.Content = new StackPanel { Spacing = 0, Children = { bar, header } };
                window.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                using (window.CaptureRenderedFrame()) { }
                window.InvalidateVisual();
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = window.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-healthy-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                window.Close();

                // The same run, said the way the header said it before the fix: silence measured from the run's start, and
                // the run's first event named as the last thing heard.
                Application.Current.RequestedThemeVariant = theme;
                var old = new Window { Width = 820, Height = 150 };
                var oldBar = new LivePlanBar(id => id);
                oldBar.Refresh(session, running: true);
                var oldHeader = new LiveActivityHeader(workspace);
                oldHeader.Apply(true, false, SessionStatus.Running, "", "OpenCode started working", 5, TimeSpan.FromSeconds(68), TimeSpan.FromSeconds(68),
                    "OpenCode is working", "step 4 of 5", lastHeard: "OpenCode started working", lastHeardAt: null);
                old.Content = new StackPanel { Spacing = 0, Children = { oldBar, oldHeader } };
                old.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                old.UpdateLayout();
                using (old.CaptureRenderedFrame()) { }
                old.InvalidateVisual();
                old.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var oldBitmap = old.CaptureRenderedFrame();
                oldBitmap!.Save(Path.Combine(output, $"{label}-healthy-before-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                old.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }

    private static Session Session()
    {
        var started = DateTimeOffset.UtcNow.AddSeconds(-68);
        var session = new Session
        {
            Title = "Create five files", Project = "trex-demo", Status = SessionStatus.Running,
            Request = "Create five files in this project.", Team = "Software Engineering", Agents = ["OpenCode"],
            Tasks =
            [
                new() { Id = "t1", Title = "Create q1.txt", State = TaskState.Done },
                new() { Id = "t2", Title = "Create q2.txt", State = TaskState.Done },
                new() { Id = "t3", Title = "Create q3.txt", State = TaskState.Done },
                new() { Id = "t4", Title = "Create q4.txt", State = TaskState.Running, Started = DateTimeOffset.UtcNow.AddSeconds(-8) },
                new() { Id = "t5", Title = "Create q5.txt", State = TaskState.Queued },
            ],
        };
        void Add(string id, RuntimeEventKind kind, string title, int at) =>
            RuntimeEvents.Append(session, new()
            {
                Id = id, Kind = kind, Source = RuntimeEventSource.Provider, Agent = "OpenCode", Provider = "OpenCode",
                Model = "Auto model", RunId = "run-1", TaskId = "t4", Title = title, At = started.AddSeconds(at),
            });
        Add("e1", RuntimeEventKind.AgentStarted, "OpenCode started working", 0);
        Add("e2", RuntimeEventKind.CommandCompleted, "Ran ls -la q1.txt", 30);
        Add("e3", RuntimeEventKind.FileChanged, "Wrote q3.txt", 50);
        Add("e4", RuntimeEventKind.CommandCompleted, "Ran ls -la q3.txt", 67);
        return session;
    }
}
