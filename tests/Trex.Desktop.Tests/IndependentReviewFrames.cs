using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// One frame for the independent review, because the point of it is that the person sees it where they accept the work rather than
/// only in the activity feed. Skipped unless TREX_INDEPENDENT_REVIEW_FRAMES_OUT is set.
/// </summary>
public sealed class IndependentReviewFrames
{
    [AvaloniaFact]
    public void Render_independent_review_frame()
    {
        var output = Environment.GetEnvironmentVariable("TREX_INDEPENDENT_REVIEW_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var root = Path.Combine(Path.GetTempPath(), "trex-independent-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var session = new Session
        {
            Title = "Add a saved quarterly report", Request = "Add a saved quarterly report to this project.",
            Mode = "build", Status = SessionStatus.Complete, Project = root, Team = "Software Engineering",
            Agents = ["OpenCode"], CreatedAt = DateTimeOffset.Now.AddMinutes(-6), CompletedAt = DateTimeOffset.Now,
        };
        session.Outcome = new Outcome
        {
            Headline = "Saved the quarterly report", Reason = "Wrote report.md with the figures from the summary you asked for.",
            ReviewStatus = "Independent review: 3 items",
            Verification = "Independent review by Codex: 1 unsupported claim, 1 change outside the request, 1 thing left unchecked.",
        };
        session.IndependentReview = new IndependentReviewResult
        {
            Reviewer = "Codex", Provider = "openai",
            UnsupportedClaims = ["Says the report covers Q4; no task read any Q4 figure."],
            OutsideRequest = ["Rewrote the README, which the request did not mention."],
            Unchecked = ["Nobody ran the numbers against the source spreadsheet."],
        };
        core.Sessions.Save(session);
        var workspace = new Workspace(core, null);
        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
            main.Show();
            workspace.ShowSession(session);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            using (main.CaptureRenderedFrame()) { }
            main.InvalidateVisual();
            main.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            using var frame = main.CaptureRenderedFrame();
            frame!.Save(Path.Combine(output, "independent-review.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            main.Close();
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }
}
