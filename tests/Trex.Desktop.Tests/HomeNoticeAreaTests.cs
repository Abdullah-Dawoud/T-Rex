using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The notices above the run are one area in one shape: a notice is a single line, every notice uses the same strip, and
/// the area sits above the run header. A second notice added later has to look like the first, not like a new announcement.
/// </summary>
public sealed class HomeNoticeAreaTests
{
    [Fact]
    public void Every_notice_uses_the_same_strip()
    {
        var first = HomePage.NoticeStrip(new TextBlock { Text = "First notice" }, "First");
        var second = HomePage.NoticeStrip(new TextBlock { Text = "Second notice" }, "Second");
        Assert.Equal(first.Margin, second.Margin);
        Assert.Equal(first.Padding, second.Padding);
        Assert.Equal(first.CornerRadius, second.CornerRadius);
        Assert.Equal(first.Classes, second.Classes);
        Assert.Contains("panel", first.Classes);
        // One line each: the strip adds no height of its own beyond its padding.
        Assert.Equal(new Thickness(16, 4, 16, 4), first.Margin);
        Assert.Equal(new Thickness(12, 6, 8, 6), first.Padding);
    }

    [AvaloniaFact]
    public void The_trust_notice_is_one_line_above_the_run_header_and_keeps_both_answers()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-notice-area-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "note.txt"), "hello\n");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        var session = new Session { Title = "Frame", Status = SessionStatus.Complete, Request = "Add a line to note.txt" };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Source = RuntimeEventSource.Synthetic, Agent = "Frame fixture", Title = "Frame fixture started working" });
        workspace.ShowSession(session);
        var main = new MainWindow(workspace) { Width = 1200, Height = 820 };
        main.Navigate("home");
        main.Show();
        main.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        try
        {
            var notice = Assert.Single(main.GetVisualDescendants().OfType<Border>()
                .Where(border => AutomationProperties.GetName(border) == "Folder trust"));
            // One line, not a card: the strip is the height of the run header, well under a quarter of the page.
            Assert.True(notice.Bounds.Height <= 56, $"The trust notice is {notice.Bounds.Height} px tall.");
            // Both answers are still there and still actionable.
            var answers = notice.GetVisualDescendants().OfType<Button>()
                .Select(button => AutomationProperties.GetName(button)).ToArray();
            Assert.Contains("Trust this folder for routine file access", answers);
            Assert.Contains("Keep this folder in restricted mode", answers);
            // The area is above the run header, so the run is what a person sees first.
            var header = Assert.Single(main.GetVisualDescendants().OfType<LiveActivityHeader>());
            Assert.True(notice.TranslatePoint(default, main)!.Value.Y < header.TranslatePoint(default, main)!.Value.Y);
            // The notice area holds notices only: nothing else was folded into it.
            var area = Assert.IsType<StackPanel>(notice.Parent);
            Assert.Same(notice, Assert.Single(area.Children));
            Assert.Equal(0, area.Spacing);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}

/// <summary>
/// The transcript ends above the composer at every width. Text running under the reply box, sliced through the middle of a
/// line, is what makes a window look unfinished, and the narrow window showed it worst.
/// </summary>
public sealed class HomeTranscriptLayoutTests
{
    [AvaloniaTheory]
    [InlineData(720, 700)]
    [InlineData(900, 700)]
    [InlineData(1200, 820)]
    public void The_transcript_ends_above_the_composer(int width, int height)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-transcript-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "note.txt"), "hello\n");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        var session = new Session { Title = "Frame", Status = SessionStatus.Complete, Request = "Add a line to note.txt" };
        for (var index = 0; index < 24; index++)
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Source = RuntimeEventSource.Synthetic, Agent = "Frame fixture", Title = "Checked item " + index, Path = "note.txt" });
        workspace.ShowSession(session);
        var main = new MainWindow(workspace) { Width = width, Height = height };
        main.Navigate("home");
        main.Show();
        main.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        main.UpdateLayout();
        try
        {
            var composer = Assert.Single(main.GetVisualDescendants().OfType<TextBox>()
                .Where(box => AutomationProperties.GetName(box) == "Request"));
            var composerTop = composer.TranslatePoint(default, main)!.Value.Y;
            var scroll = Assert.Single(main.GetVisualDescendants().OfType<Trex.Desktop.Ui.FollowScrollView>().Where(view => view.Name == "ConversationFollow"));
            var scrollBottom = scroll.TranslatePoint(new Point(0, scroll.Bounds.Height), main)!.Value.Y;
            Assert.True(scrollBottom <= composerTop - 8, $"At {width} the transcript ends at {scrollBottom:0} and the composer starts at {composerTop:0}.");
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
        }
    }
}
