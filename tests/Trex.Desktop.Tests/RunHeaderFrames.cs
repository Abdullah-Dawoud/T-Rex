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

                // A run that really has gone quiet: the newest event is past the stall limit, so the warning must appear and
                // the number in it must be that event's age. The age comes from the header's own measure, not from a literal.
                var stalledSession = Session(quietFor: TimeSpan.FromMinutes(11.5));
                workspace.ShowSession(stalledSession);
                var stalledHeader = new LiveActivityHeader(workspace);
                var silence = stalledHeader.Silence(stalledSession);
                var newest = LiveActivityHeader.NewestActivity(stalledSession);
                var stallAfter = LiveActivityClock.StallAfter(workspace.Settings.TimeLimits.StallMinutes);
                var stalledBar = new LivePlanBar(id => id);
                stalledBar.Refresh(stalledSession, running: true);
                stalledHeader.Apply(true, silence > stallAfter, SessionStatus.Running, "", "Create q4.txt", 5, TimeSpan.FromMinutes(11.5), silence,
                    "OpenCode is working", "step 4 of 5", lastHeard: newest.Title, lastHeardAt: newest.At);
                var stalledWindow = new Window { Width = 820, Height = 150 };
                stalledWindow.Content = new StackPanel { Spacing = 0, Children = { stalledBar, stalledHeader } };
                stalledWindow.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                stalledWindow.UpdateLayout();
                using (stalledWindow.CaptureRenderedFrame()) { }
                stalledWindow.InvalidateVisual();
                stalledWindow.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var stalledBitmap = stalledWindow.CaptureRenderedFrame();
                stalledBitmap!.Save(Path.Combine(output, $"{label}-stalled-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                stalledWindow.Close();

                // A long command in flight: nothing has arrived for two minutes because the step is still running. The line
                // must say that, not "no update".
                var busySession = Session(quietFor: TimeSpan.FromMinutes(2.4));
                workspace.ShowSession(busySession);
                var busyHeader = new LiveActivityHeader(workspace);
                var busyQuiet = busyHeader.Silence(busySession);
                var busyTask = busySession.Tasks.First(task => task.State == TaskState.Running);
                var busyBar = new LivePlanBar(id => id);
                busyBar.Refresh(busySession, running: true);
                busyHeader.Apply(true, false, SessionStatus.Running, "", "Create q4.txt", 5, TimeSpan.FromMinutes(2.5), busyQuiet,
                    "OpenCode is working", "step 4 of 5", lastHeard: LiveActivityHeader.NewestActivity(busySession).Title,
                    lastHeardAt: LiveActivityHeader.NewestActivity(busySession).At,
                    busyStep: busyTask.Title, busyFor: busyTask.Started is { } busyStart ? DateTimeOffset.UtcNow - busyStart : TimeSpan.Zero);
                var busyWindow = new Window { Width = 820, Height = 150 };
                busyWindow.Content = new StackPanel { Spacing = 0, Children = { busyBar, busyHeader } };
                busyWindow.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                busyWindow.UpdateLayout();
                using (busyWindow.CaptureRenderedFrame()) { }
                busyWindow.InvalidateVisual();
                busyWindow.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var busyBitmap = busyWindow.CaptureRenderedFrame();
                busyBitmap!.Save(Path.Combine(output, $"{label}-busy-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                busyWindow.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }

    private static Session Session(TimeSpan? quietFor = null)
    {
        // The newest event sits this far in the past, so a frame can show a run that really has gone quiet.
        var started = quietFor is { } quiet ? DateTimeOffset.UtcNow - quiet - TimeSpan.FromSeconds(68) : DateTimeOffset.UtcNow.AddSeconds(-68);
        var session = new Session
        {
            Title = "Create five files", Project = "trex-demo", Status = SessionStatus.Running,
            Request = "Create five files in this project.", Team = "Software Engineering", Agents = ["OpenCode"],
            Tasks =
            [
                new() { Id = "t1", Title = "Create q1.txt", State = TaskState.Done },
                new() { Id = "t2", Title = "Create q2.txt", State = TaskState.Done },
                new() { Id = "t3", Title = "Create q3.txt", State = TaskState.Done },
                new() { Id = "t4", Title = "Create q4.txt", State = TaskState.Running, Started = started.AddSeconds(50) },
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
