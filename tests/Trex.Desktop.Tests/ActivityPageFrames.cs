using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for the Activity page: the list, the detail beside or under it, and the verdict a row prints. Rendered through
/// the headless renderer so the question "is the detail box cut off at this width" is answered by a picture.
/// Skipped unless TREX_ACTIVITY_FRAMES_OUT is set.
/// </summary>
public sealed class ActivityPageFrames
{
    [AvaloniaFact]
    public void Render_activity_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_ACTIVITY_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_ACTIVITY_FRAMES_LABEL") ?? "activity";

        var root = Path.Combine(Path.GetTempPath(), "trex-activity-frames-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "trex-demo");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        foreach (var session in Sessions(project, root)) core.Sessions.Save(session);
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var (width, height) in new[] { (1356, 847), (900, 700) })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = width, Height = height };
                main.Navigate("sessions");
                main.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-{theme.Key}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }

    private static Session[] Sessions(string project, string root)
    {
        Session Make(string title, SessionStatus status, string review, string projectPath, int minutesAgo, int tasks)
        {
            var session = new Session
            {
                Title = title, Project = projectPath, Status = status, Request = title,
                Team = "Software Engineering", Agents = ["OpenCode"], CreatedAt = DateTimeOffset.Now.AddMinutes(-minutesAgo),
                CompletedAt = DateTimeOffset.Now.AddMinutes(-minutesAgo),
                Outcome = new Outcome { ReviewStatus = review, ProductionReady = status == SessionStatus.OutputReadyReviewIncomplete },
            };
            for (var index = 0; index < tasks; index++)
                session.Tasks.Add(new() { Id = "t" + index, Title = "Step " + index, State = TaskState.Done });
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.TaskCompleted, Title = SessionStatusText.Label(status, true, review), State = status.ToString(), OutputReady = true, At = DateTimeOffset.Now.AddMinutes(-minutesAgo) });
            return session;
        }
        return
        [
            Make("Save a file named hello3.txt in this project with one line: hello from trex.", SessionStatus.OutputReadyReviewIncomplete, "Review Failed", project, 60, 1),
            // Two attempts of one request, so the frame shows the fold: the newest attempt carries the result and the row
            // says how many attempts it took.
            Make("Save a file named hello2.txt in this project with one line: hello from trex.", SessionStatus.OutputReadyReviewIncomplete, "Review Failed", project, 150, 1),
            Make("Save a file named hello2.txt in this project with one line: hello from trex.", SessionStatus.Complete, "", project, 120, 1),
            Make("Reply with exactly: the sea is calm tonight.", SessionStatus.Interrupted, "", project, 180, 0),
            Make("Write a two-line poem about the sea.", SessionStatus.OutputReadyReviewIncomplete, "Review Skipped", Path.Combine(root, "other"), 240, 2),
        ];
    }
}
