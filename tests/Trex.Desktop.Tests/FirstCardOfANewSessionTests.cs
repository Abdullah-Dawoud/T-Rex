using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// On 6505a0f two of four approval cards could not be answered, and both were the first card of a freshly started session: one was drawn but frozen
/// (no hover, no hit-test, no tab stop, its timer stuck while the header kept counting) and one was logged as shown with no card on screen at all.
/// These tests state the invariant those failures broke: a pending approval for the chat on screen has exactly one card in the window, that card is
/// on screen, and a synthetic click at its centre answers it. They pass on this build, so they guard the path rather than reproduce the fault.
/// </summary>
public sealed class FirstCardOfANewSessionTests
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

    private static ApprovalRequest Request() =>
        new("Allow agents to change files?", "The plan changes files in the project.", ["fixture"])
        { Capability = "write-project", Risk = ApprovalRisk.WorkspaceWrite, ToolId = "write-project" };

    [AvaloniaFact]
    public async Task The_first_card_of_a_new_session_is_one_card_in_the_window_and_it_answers_a_click()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-first-card-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("home");
            Pump(main);

            // A brand new session, opened the way the composer opens one, and then its very first approval.
            var session = new Session { Id = "fresh-" + Guid.NewGuid().ToString("N"), Project = project };
            workspace.ShowSession(session);
            Pump(main);
            var pending = workspace.RequestApprovalAsync(Request(), CancellationToken.None);
            Pump(main);
            Pump(main);

            var cards = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").ToArray();
            var ids = $"Workspace.Session.Id='{workspace.Session?.Id}' pending={string.Join(",", workspace.PendingApprovals.Select(item => item.Id))} "
                + $"thread={string.Join(",", workspace.Thread.Select(turn => turn.Id))} cardsInWindow={cards.Length}";

            // One card, on screen, and hit-testable: a synthetic click at its centre answers the approval.
            Assert.True(cards.Length == 1, ids);
            var card = cards[0];
            Assert.True(card.IsEffectivelyVisible, ids);
            Assert.True(card.Bounds.Width > 0 && card.Bounds.Height > 0, ids);
            Assert.Equal(ApprovalDecision.Allow, await Click(main, card, pending));

            // The round before the tester's stuck card had two cards in a row: the card after an answered card behaves the same way.
            var second = workspace.RequestApprovalAsync(Request(), CancellationToken.None);
            Pump(main);
            Pump(main);
            var again = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").ToArray();
            Assert.True(again.Length == 1, $"after an answered card: cardsInWindow={again.Length} pending={string.Join(",", workspace.PendingApprovals.Select(item => item.Id))}");
            Assert.True(again[0].IsEffectivelyVisible && again[0].Bounds.Width > 0, "the card after an answered card is not on screen");
            Assert.Equal(ApprovalDecision.Allow, await Click(main, again[0], second));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [AvaloniaFact]
    public async Task A_card_survives_switching_to_another_chat_and_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-switch-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("home");
            Pump(main);
            var first = new Session { Id = "first-" + Guid.NewGuid().ToString("N"), Project = project };
            workspace.ShowSession(first);
            Pump(main);
            var pending = workspace.RequestApprovalAsync(Request(), CancellationToken.None);
            Pump(main);
            Pump(main);
            workspace.ShowSession(new Session { Id = "other-" + Guid.NewGuid().ToString("N"), Project = project });
            Pump(main);
            Pump(main);
            workspace.ShowSession(first);
            Pump(main);
            Pump(main);
            var cards = main.GetVisualDescendants().OfType<Button>()
                .Where(button => AutomationProperties.GetName(button) == "Allow once").ToArray();
            Assert.True(cards.Length == 1, $"after switching chats: cardsInWindow={cards.Length} pending={string.Join(",", workspace.PendingApprovals.Select(item => item.Id))} shown={workspace.Session?.Id}");
            Assert.True(cards[0].IsEffectivelyVisible && cards[0].Bounds.Width > 0, "the card is in the tree but not on screen after a chat switch");
            Assert.Equal(ApprovalDecision.Allow, await Click(main, cards[0], pending));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A real click at the card's own button, through the window's input manager, then the decision the engine received.</summary>
    private static async Task<ApprovalDecision> Click(MainWindow main, Button button, Task<ApprovalDecision> pending)
    {
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), main);
        Assert.NotNull(centre);
        main.MouseMove(centre!.Value);
        Pump(main);
        main.MouseDown(centre.Value, Avalonia.Input.MouseButton.Left);
        main.MouseUp(centre.Value, Avalonia.Input.MouseButton.Left);
        Pump(main);
        return await pending.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
