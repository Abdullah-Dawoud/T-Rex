using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
/// r55's instrument caught the tester's swallowed click: the first press reached the window while it was active and landed on the light-dismiss overlay
/// instead of the button, and the second press hit the button. An overlay exists while a popup is open, and the card's own "More choices" carried a
/// hover tip, so resting on the card opened a popup over the buttons. The card's buttons now carry no tip, so the card cannot open a popup above itself.
/// The overlay itself cannot be created in this headless harness, so that end of it stays a tester-verified claim, not a tested one.
/// </summary>
public sealed class CardPopupTests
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

    [AvaloniaFact]
    public async Task The_card_opens_no_popup_above_its_own_buttons()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-popup-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            main.Width = 900;
            main.Height = 700;
            main.Show();
            main.Navigate("home");
            Pump(main);
            workspace.ShowSession(new Session { Id = "popup-" + Guid.NewGuid().ToString("N"), Project = project });
            Pump(main);
            var pending = workspace.RequestApprovalAsync(new ApprovalRequest("Allow OpenCode to run #1?",
                "Create r56a.txt", ["OpenCode"]) { Capability = "task-access:write;", Risk = ApprovalRisk.WorkspaceWrite, TaskId = "task-a", ToolId = "task-access" },
                CancellationToken.None);
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }

            // The card carries its approval's id on Tag, so the card is found by that and not by whichever container happens to hold a button.
            var card = main.GetVisualDescendants().OfType<Control>()
                .Where(control => control.Tag as string is { Length: > 0 } tag && workspace.PendingApprovals.Any(approval => approval.Id == tag))
                .OrderByDescending(control => control.Bounds.Height)
                .First();
            var buttons = card.GetVisualDescendants().OfType<Button>().ToArray();
            var withTip = buttons
                .Where(button => ToolTip.GetTip(button) is not null)
                .Select(button => $"{AutomationProperties.GetName(button)}: {ToolTip.GetTip(button)}")
                .ToArray();
            // A tip on a button is a popup over the card, and the popup's overlay takes the first press meant for the buttons.
            Assert.True(withTip.Length == 0, "these card buttons open a popup above the card: " + string.Join(" | ", withTip));
            // The control that used to carry one is still there and still named for a screen reader.
            Assert.Contains(buttons, button => AutomationProperties.GetName(button) == "More choices");
            workspace.ResolveApproval(workspace.PendingApprovals.First().Id, ApprovalScope.Deny);
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
