using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for one Activity card, so the layout that keeps a run away from a navigation is judged from a picture. Skipped unless
/// TREX_ACTIVITY_FRAMES_OUT is set.
/// </summary>
public sealed class ActivityCardFrames
{
    [AvaloniaFact]
    public void Render_activity_card_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_ACTIVITY_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_ACTIVITY_FRAMES_LABEL") ?? "after";

        var root = Path.Combine(Path.GetTempPath(), "trex-activity-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "trex-demo");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.SaveSettings(core.Settings);
        var workspace = new Workspace(core, project);
        var session = new Session
        {
            Id = "20261209-063224-e14d6e", Project = project, Status = SessionStatus.Interrupted, Leader = "OpenCode",
            Request = "Create z9.txt in this project with one line: hello z9", Mode = "build",
        };
        session.Agents.Add("OpenCode");
        session.Runs.Add(new RunRecord { Agent = "OpenCode", Model = "claude-sonnet-4.5" });
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Start, Text = "Request received" });
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Approval, Text = "Stopped waiting for your approval to change files" });
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Warning, Text = "T-Rex stopped while this request was running. Nothing was restarted automatically." });
        core.Sessions.Save(session);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
                main.Show();
                main.Navigate("sessions");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-activity-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = originalTheme; workspace.Shutdown(); }
    }
}
