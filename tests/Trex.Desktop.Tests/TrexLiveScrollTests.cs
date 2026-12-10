using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.VisualTree;
using Trex.Core.Orchestration;

namespace Trex.Desktop.Tests;

public sealed class TrexLiveScrollTests
{
    [AvaloniaFact]
    public async Task Home_uses_following_conversation_and_exposes_observed_agent_from_current_task()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-home-experience-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Title = "Synthetic task", Status = SessionStatus.Unverified, Request = "Inspect retained output" };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Observed engineer", Provider = "Fixture", Model = "Review-model", RunId = "run" });
        workspace.ShowSession(session);
        var page = new HomePage(main); var host = new Window { Width = 900, Height = 700, Content = page.View }; host.Show();
        try
        {
            await Settle(host);
            Assert.Contains(page.View.GetVisualDescendants().OfType<FollowScrollView>(), item => item.Name == "ConversationFollow");
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("Observed engineer", StringComparison.Ordinal) == true);
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBox>(), box => box.PlaceholderText != "Search activity" && box.IsEnabled);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Appends_follow_at_bottom_but_preserve_manual_reading_until_jump()
    {
        var rows = new StackPanel();
        for (var i = 0; i < 100; i++) rows.Children.Add(new TextBlock { Text = "Observed line " + i, Height = 30 });
        var follow = new FollowScrollView(new ScrollViewer { Content = rows }, animateAppends: true);
        var host = new Window { Width = 600, Height = 400, Content = follow };
        host.Show();
        try
        {
            await Settle(host);
            Assert.True(follow.IsFollowing); Assert.True(follow.Scroll.Offset.Y > 2000);
            var initial = follow.Scroll.Offset.Y;
            rows.Children.Add(new TextBlock { Text = "Latest actual appended line", Height = 80 });
            if (TextShimmer.MotionEnabled)
            {
                host.UpdateLayout();
                Assert.InRange(follow.Scroll.Offset.Y, initial, initial + 79);
            }
            for (var attempt = 0; attempt < 20 && follow.Scroll.Offset.Y < initial + 79; attempt++) await Settle(host);
            Assert.InRange(follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height - follow.Scroll.Offset.Y, -1, 2);
            // The reader wheels back up: input is the only thing that counts as choosing a place. Assert the wheel actually moved the
            // view, so a broken wheel path cannot pass by leaving the offset at the end.
            var atBottom = follow.Scroll.Offset.Y;
            var over = follow.Scroll.TranslatePoint(new Point(follow.Scroll.Bounds.Width / 2, 20), host);
            Assert.NotNull(over);
            host.MouseMove(over!.Value);
            for (var notch = 0; notch < 4; notch++) host.MouseWheel(over.Value, new Vector(0, 1));
            await Settle(host);
            var reading = follow.Scroll.Offset.Y;
            Assert.False(follow.IsFollowing);
            Assert.True(reading < atBottom - 1, $"the wheel left the view at the end: {reading:F0} of {atBottom:F0}");
            Assert.True(reading > 1, $"the wheel took the view to the top, which is not above the end: {reading:F0}");
            rows.Children.Add(new TextBlock { Text = "New evidence while reading", Height = 300 }); await Settle(host);
            Assert.InRange(follow.Scroll.Offset.Y, reading - 1, reading + 1); Assert.True(follow.JumpToLatestButton.IsVisible);
            host.Height = 550; await Settle(host);
            Assert.InRange(follow.Scroll.Offset.Y, reading - 1, reading + 1);
            // Jump to latest is the app's own action, not the reader's scroll, and it says so by setting following itself.
            follow.JumpToLatestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Settle(host);
            Assert.True(follow.IsFollowing); Assert.False(follow.JumpToLatestButton.IsVisible);
            Assert.InRange(follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height - follow.Scroll.Offset.Y, -1, 2);
            rows.Children.Add(new TextBlock { Text = "Another appended line", Height = 300 });
            host.UpdateLayout();
            // Leaving the end again, and coming back to it, both by input: reaching the end with the wheel resumes following.
            host.MouseMove(over.Value);
            for (var notch = 0; notch < 3; notch++) host.MouseWheel(over.Value, new Vector(0, 1));
            await Settle(host);
            var readingAgain = follow.Scroll.Offset.Y;
            Assert.False(follow.IsFollowing);
            Assert.True(readingAgain < follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height - 1,
                $"the wheel did not leave the end: {readingAgain:F0} of {follow.Scroll.Extent.Height - follow.Scroll.Viewport.Height:F0}");
            // Back to the end, by input. How far one notch moves the view is not the same on every platform (the step follows the theme's
            // line height), so the wheel runs until the view is at the end instead of a fixed count that assumes one platform's distance.
            // One notch at a time, settled: a notch that does not move the view is the failure this test is about, and the message says
            // which of the two happened.
            var before = follow.Scroll.Offset.Y;
            var trail = new List<string>();
            for (var notch = 0; notch < 40; notch++)
            {
                host.MouseWheel(over.Value, new Vector(0, -1));
                await Settle(host);
                var now = follow.Scroll.Offset.Y;
                // The end is the scroll surface's own limit, the same number FollowScrollView follows, so a platform whose layout reports it
                // differently from Extent minus Viewport cannot make this loop chase a place the view is not allowed to reach.
                var bottom = follow.Scroll.ScrollBarMaximum.Y;
                trail.Add($"{notch + 1}:{before:F0}->{now:F0} following={follow.IsFollowing}");
                if (trail.Count > 6) trail.RemoveAt(0);
                if (now >= bottom - 1) break;
                Assert.True(now >= before - 1, $"the wheel stopped moving the view at {now:F0} of {before:F0}, {notch + 1} notches in, bottom {bottom:F0}");
                before = now;
            }
            // The numbers go in the message because this test fails on platforms this machine cannot run: the bare sentence cannot say whether the
            // view never moved, moved and stayed short of the end, or reached the end and did not follow. The last few notches are enough to tell
            // those apart, and the guard above only reports backwards movement.
            Assert.True(follow.IsFollowing,
                $"wheeling back to the end did not resume following: offset {follow.Scroll.Offset.Y:F0}, bottom {follow.Scroll.ScrollBarMaximum.Y:F0}, last notches [{string.Join(", ", trail)}]");
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Home_question_and_live_refresh_preserve_reading_focus_and_agent_disclosure()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-home-read-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var session = new Session { Title = "Synthetic long task", Status = SessionStatus.Unverified, Request = string.Join('\n', Enumerable.Repeat("Read this earlier conversation line. تحقق من المصدر الحالي.", 120)) };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Observed engineer", RunId = "run" });
        workspace.ShowSession(session);
        var page = new HomePage(main); var host = new Window { Width = 900, Height = 700, Content = page.View }; host.Show();
        try
        {
            await Settle(host);
            var follow = page.View.GetVisualDescendants().OfType<FollowScrollView>().Single(item => item.Name == "ConversationFollow");
            var work = page.View.GetVisualDescendants().OfType<HomeLiveView>().Single();
            if (!work.DetailsOpen) work.ToggleDetails(); Assert.True(work.DetailsOpen);
            work.ToggleDetails();
            // The reader leaves the end with the wheel, which is the only thing that makes a place theirs; the offset is then whatever
            // the wheel produced, and that is the number the rest of the test holds.
            await Settle(host);
            var atEnd = follow.Scroll.Offset.Y;
            var overConversation = follow.Scroll.TranslatePoint(new Point(follow.Scroll.Bounds.Width / 2, 20), host);
            Assert.NotNull(overConversation);
            host.MouseMove(overConversation!.Value);
            for (var notch = 0; notch < 4; notch++) host.MouseWheel(overConversation.Value, new Vector(0, 1));
            await Settle(host);
            var reading = follow.Scroll.Offset.Y;
            Assert.False(follow.IsFollowing, $"Extent={follow.Scroll.Extent}, viewport={follow.Scroll.Viewport}, offset={follow.Scroll.Offset}");
            Assert.True(reading < atEnd - 1, $"the wheel left the view at the end: {reading:F0} of {atEnd:F0}");
            Assert.True(reading > 1, $"the wheel took the view to the top, which is not above the end: {reading:F0}");
            page.SetRequest("Unsent draft");
            var composer = page.View.GetVisualDescendants().OfType<TextBox>().Single(item => item.Text == "Unsent draft"); Assert.True(composer.IsFocused);
            var question = workspace.AskUserAsync(new PendingQuestion { From = "Observed engineer", Question = "Which evidence should be retained?" }, CancellationToken.None);
            await Settle(host);
            Assert.True(composer.IsFocused); Assert.Equal("Unsent draft", composer.Text);
            Assert.InRange(follow.Scroll.Offset.Y, reading - 1, reading + 1);
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.CommandOutput, Agent = "Observed engineer", RunId = "run", Title = "New output", Detail = new string('x', 500) });
            workspace.ShowSession(session); await Settle(host);
            Assert.False(page.View.GetVisualDescendants().OfType<HomeLiveView>().Single().DetailsOpen);
            Assert.InRange(follow.Scroll.Offset.Y, reading - 1, reading + 1); Assert.True(composer.IsFocused);
            workspace.Answer(null); await question;
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    private static async Task Settle(Window host)
    {
        for (var i = 0; i < 5; i++) { host.UpdateLayout(); Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
    }
}
