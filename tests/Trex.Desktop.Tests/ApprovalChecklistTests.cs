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
/// Work order item 28: when every pending item was sensitive the checklist still offered "Approve all (0)", a primary
/// button that did nothing. It is now left out, the card says why, and "Deny all" stays.
/// </summary>
public sealed class ApprovalChecklistTests
{
    [AvaloniaFact]
    public void A_checklist_of_only_sensitive_items_has_no_Approve_all_button()
    {
        WithWorkspace((workspace, project) =>
        {
            var checklist = PermissionsView.Checklist(workspace, [Pending(project, ApprovalRisk.Network), Pending(project, ApprovalRisk.Destructive)]);
            var names = Names(checklist);
            Assert.DoesNotContain(names, name => name.StartsWith("Approve all", StringComparison.Ordinal));
            Assert.Contains("Deny all", names);
            Assert.Contains(checklist.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text?.Contains("nothing to approve all at once", StringComparison.Ordinal) == true);
        });
    }

    [AvaloniaFact]
    public void A_checklist_with_routine_items_counts_only_those_in_Approve_all()
    {
        WithWorkspace((workspace, project) =>
        {
            var checklist = PermissionsView.Checklist(workspace, [Pending(project, ApprovalRisk.ReadOnly), Pending(project, ApprovalRisk.Network)]);
            Assert.Contains("Approve all (1)", Names(checklist));
        });
    }

    private static string[] Names(Control control) =>
        control.GetLogicalDescendants().OfType<Button>().Select(button => AutomationProperties.GetName(button) ?? button.Content?.ToString() ?? "").ToArray();

    private static PendingRuntimeApproval Pending(string project, ApprovalRisk risk)
    {
        var request = new ApprovalRequest("Allow fixture action?", "A fixture action.", ["Fixture"]) { Risk = risk, Provider = "fixture-provider", TaskId = "task-a" };
        return new PendingRuntimeApproval(request.DecisionId, request, project, "chat");
    }

    private static void WithWorkspace(Action<Workspace, string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-checklist-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var workspace = new Workspace(new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))), project);
        try { test(workspace, project); }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
