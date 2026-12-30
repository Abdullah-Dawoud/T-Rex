using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexHomeOverhaulVisualTests
{
    [AvaloniaFact]
    public void Home_overhaul_renders_roster_tables_usage_and_folded_activity()
    {
        var output = Environment.GetEnvironmentVariable("TREX_VISUAL_OUTPUT");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-overhaul-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.EnabledAgents = ["codex", "claude-code", "opencode"];
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("home"); main.Show();
            var session = new Session { Title = "Add login", Request = "Add a login page", Status = SessionStatus.Complete, Mode = "build",
                Outcome = new Outcome { Headline = "Login page added", Reason = "## Summary\nAdded a login page with validation and tests.", Done = 2 } };
            session.Tasks.Add(new TaskItem { Id = "task-0001", Title = "Build login form", Agent = "codex", State = TaskState.Done, Result = "Form added with validation.", Started = DateTimeOffset.UtcNow.AddMinutes(-3), Ended = DateTimeOffset.UtcNow.AddMinutes(-1), AffectedFiles = ["src/Login.cs"] });
            session.Tasks.Add(new TaskItem { Id = "task-0002", Title = "Review and test", Agent = "claude-code", State = TaskState.Done, Result = "All tests pass.", Started = DateTimeOffset.UtcNow.AddMinutes(-1), Ended = DateTimeOffset.UtcNow });
            session.Changes.Add(new FileChange { Path = "src/Login.cs", Kind = "added", Added = 120, Removed = 0 });
            session.Changes.Add(new FileChange { Path = "tests/LoginTests.cs", Kind = "added", Added = 44, Removed = 0 });
            workspace.ShowSession(session); main.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            using (var frame = main.CaptureRenderedFrame())
            {
                VisualAssert.Rendered(main, frame, "home overhaul");
                if (output is { Length: > 0 }) { Directory.CreateDirectory(output); frame.Save(Path.Combine(output, "home-overhaul.png"), PngBitmapEncoderOptions.Default); }
            }
            // The work settings flyout belongs to an installed agent. A host with none, such as a CI runner, has no flyout to render.
            if (main.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Flyout is Flyout { Content: Control }) is { } tune)
            {
                var content = (Control)((Flyout)tune.Flyout!).Content!;
                ((Flyout)tune.Flyout!).Content = null;
                var host = new Window { Width = 360, Height = 380, Content = new Border { Padding = new Thickness(16), Child = content } };
                host.Show(); host.UpdateLayout();
                using var flyoutFrame = host.CaptureRenderedFrame();
                VisualAssert.Rendered(host, flyoutFrame, "tune flyout");
                if (output is { Length: > 0 }) flyoutFrame.Save(Path.Combine(output, "tune-flyout.png"), PngBitmapEncoderOptions.Default);
                host.Close();
            }
            foreach (var line in main.GetVisualDescendants().OfType<Button>().Where(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Details of this answer, hidden").ToList())
                line.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.Contains("Execution summary", texts);
            Assert.Contains("Changes", texts);
            Assert.Contains(texts, text => text.StartsWith("Files changed (2)")); // what was done stands behind the details line
            var names = string.Join("|", main.GetVisualDescendants().OfType<Button>().Select(button => Avalonia.Automation.AutomationProperties.GetName(button) + ":" + button.IsEffectivelyVisible));
            Assert.True(main.GetVisualDescendants().OfType<Button>().Any(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Show activity"), $"running={workspace.IsRunning} approvals={workspace.PendingApprovals.Count} q={workspace.Question is not null} status={workspace.Session?.Status} outcome={workspace.Session?.Outcome is not null}");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
