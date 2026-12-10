using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's follow-up card was taller than the space above the composer, so its risk line and the whole button row sat below the fold while the
/// panel stayed where it was, and the card ended on a sentence that read as the end of the card. A card that needs an answer now brings its answers
/// into view when it is added. This drives a short window with a card that does not fit, the panel left above the end by the reader's own wheel, then
/// the follow-up card, and measures the Allow once button against the visible area of the panel.
/// </summary>
public sealed class PendingCardInViewTests
{
    private sealed class Consent : IWorkspaceUi
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public void Toast(string title, string message, ToastKind kind) { }
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    private static ApprovalRequest Request(string title) => new(title, Detail(14), ["OpenCode"])
    {
        Capability = "task-access:write;commands;", Risk = ApprovalRisk.Destructive, Provider = "opencode:default", TaskId = "task-a", ToolId = "task-access",
    };

    private static string Detail(int lines) => string.Join("\n\n", Enumerable.Range(1, lines).Select(line => $"Line {line} of what this request changes in the project."));

    [AvaloniaFact]
    public async Task A_pending_card_brings_its_answers_into_view_when_it_does_not_fit_above_the_composer()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-in-view-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            // A window too short to hold a card like the tester's above the composer: the shape he was in.
            main.Width = 900;
            main.Height = 420;
            main.Show();
            main.Navigate("home");
            Pump(main);
            workspace.ShowSession(new Session { Id = "short-" + Guid.NewGuid().ToString("N"), Project = project });
            Pump(main);

            // A first card, tall enough that the panel has somewhere to scroll and the reader can leave the end.
            var first = workspace.RequestApprovalAsync(Request("Allow OpenCode to run #1?"), CancellationToken.None);
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }
            var scroller = main.GetVisualDescendants().OfType<ScrollViewer>()
                .First(scroll => scroll.Extent.Height > scroll.Viewport.Height);
            var viewport = scroller.Viewport.Height;
            var extent = scroller.Extent.Height;

            // The reader scrolls back up with the wheel: the panel is left above the end, which is where the tester's panel was.
            var over = scroller.TranslatePoint(new Point(scroller.Bounds.Width / 2, 20), main);
            Assert.NotNull(over);
            main.MouseMove(over!.Value);
            for (var notch = 0; notch < 12; notch++) main.MouseWheel(over.Value, new Vector(0, 1));
            for (var pass = 0; pass < 4; pass++) { Pump(main); await Task.Delay(20); }
            var reading = scroller.Offset.Y;
            var bottom = scroller.Extent.Height - scroller.Viewport.Height;
            Assert.True(reading < bottom - 1, $"the wheel left the panel at the end (offset={reading:F0} bottom={bottom:F0}), so the shape was not reproduced");

            // The follow-up card arrives while the panel is up there, and it is taller than the visible area.
            var followUp = workspace.RequestApprovalAsync(Request("Allow OpenCode to run #2?"), CancellationToken.None);
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }

            var allow = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").Last();
            var top = allow.TranslatePoint(new Point(0, 0), scroller);
            var card = allow.GetVisualAncestors().OfType<Border>().First(border => border.GetVisualDescendants().Contains(allow));
            var what = $"viewport={viewport:F0} extent={extent:F0} readingOffset={reading:F0} "
                + $"cardHeight={card.Bounds.Height:F0} allowTop={top?.Y:F0} allowHeight={allow.Bounds.Height:F0} "
                + $"offsetAfter={scroller.Offset.Y:F0} extentAfter={scroller.Extent.Height:F0}";
            Assert.True(card.Bounds.Height > viewport, "the card fits, so this is not the shape the tester was in: " + what);
            Assert.NotNull(top);
            // Nothing arriving moves a person who scrolled up to read: the panel is exactly where they put it, and the card's answers
            // are below it rather than pulled into view.
            Assert.InRange(scroller.Offset.Y, reading - 1, reading + 1);
            Assert.True(top!.Value.Y > viewport, "the answers are inside the panel, so there is nothing for the cue to point at: " + what);

            // The cue says what is waiting, and pressing it is the way to the answers.
            var cueAbove = main.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => AutomationProperties.GetName(border) == "More of this request above");
            var cueBelow = main.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == "Answers below the panel");
            Assert.True(cueAbove is not null && cueBelow is not null, "the page carries no cue for a card whose answers are out of sight");
            Assert.True(cueBelow!.IsEffectivelyVisible, "the answers are below the panel and nothing on the page says so: " + what);
            // It names what is waiting, counted from the cards on the page rather than a fixed number.
            var waiting = workspace.PendingApprovals.Count;
            Assert.Contains(cueBelow.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? ""),
                text => text.Contains(waiting + " answer", StringComparison.Ordinal) && text.Contains("waiting below", StringComparison.Ordinal));
            cueBelow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }
            var shown = allow.TranslatePoint(new Point(0, 0), scroller);
            Assert.NotNull(shown);
            // The panel lays itself out again when the taller card arrives, so the viewport the answers have to fit in is the live one,
            // not the value captured before the card existed: measured, it is 196 now and was 190 then, and the answers sit at 164..196.
            var liveViewport = scroller.Viewport.Height;
            Assert.True(shown!.Value.Y >= -1 && shown.Value.Y + allow.Bounds.Height <= liveViewport + 1,
                "pressing the cue did not show the answers it named: " + what + $" liveViewport={liveViewport:F0} shownY={shown.Value.Y:F0}");

            Assert.Equal(ApprovalDecision.Deny, await Cancel(workspace, first, followUp));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<ApprovalDecision> Cancel(Workspace workspace, params Task<ApprovalDecision>[] pending)
    {
        foreach (var approval in workspace.PendingApprovals.ToArray()) workspace.ResolveApproval(approval.Id, ApprovalScope.Deny);
        var answers = await Task.WhenAll(pending);
        return answers[0];
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
