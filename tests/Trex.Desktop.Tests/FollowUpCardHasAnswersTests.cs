using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's second card on r49 rendered as one sentence - "This is the same request you just allowed to change files. What it adds: run commands." -
/// with no Allow once, no Deny, no More choices, no risk line and no "Waiting for you". The card existed and was in the container, so the body itself has
/// to be checked: every card that asks a question must carry the answers.
/// </summary>
public sealed class FollowUpCardHasAnswersTests
{
    private static ApprovalRequest FollowUp() => new("Allow OpenCode to run #1?", "Create r49a.txt\n\nThis is the same request you just allowed to change files. What it adds: run commands.", ["OpenCode"])
    {
        Capability = "task-access:write;commands;", Risk = ApprovalRisk.Destructive, Provider = "opencode:default", TaskId = "task-a", ToolId = "task-access",
    };

    [AvaloniaFact]
    public void A_follow_up_card_draws_its_answers_risk_and_wait_line()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-followup-card-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            var card = PermissionsView.Prompt(workspace, new PendingRuntimeApproval("follow-up-card", FollowUp(), project, "chat"));
            var window = new Window { Width = 900, Height = 700, Content = new ScrollViewer { Content = card } };
            window.Show();
            window.UpdateLayout();

            var buttons = card.GetLogicalDescendants().OfType<Button>()
                .Select(button => AutomationProperties.GetName(button) ?? "").ToArray();
            var texts = card.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            var what = $"buttons=[{string.Join(",", buttons)}] texts=[{string.Join(" | ", texts)}]";
            Assert.Contains("Allow once", buttons);
            Assert.Contains("Deny", buttons);
            Assert.DoesNotContain("More choices", buttons);
            Assert.Contains(texts, text => text.StartsWith("Risk: ", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("since ", StringComparison.Ordinal));
            Assert.True(buttons.Length > 0, what);
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
