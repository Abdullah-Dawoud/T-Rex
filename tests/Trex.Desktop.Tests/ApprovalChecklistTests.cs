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

    [AvaloniaFact]
    public void The_approval_card_puts_the_reason_above_the_decision_and_the_context_below()
    {
        WithWorkspace((workspace, project) =>
        {
            var card = PermissionsView.Prompt(workspace, Pending(project, ApprovalRisk.Network));
            var panel = Assert.IsType<StackPanel>(card);
            var allow = -1;
            var risk = -1;
            var context = -1;
            for (var index = 0; index < panel.Children.Count; index++)
            {
                var child = panel.Children[index];
                if (Names(child).Any(name => name.Contains("Allow once", StringComparison.Ordinal))) allow = index;
                if (Texts(child).Any(text => text.StartsWith("Risk ·", StringComparison.Ordinal))) risk = index;
                if (Texts(child).Any(text => text.StartsWith("Requested by ·", StringComparison.Ordinal))) context = index;
            }
            Assert.True(allow >= 0, "The card has to offer the decision.");
            Assert.True(risk >= 0, "The card has to keep the risk it is asking about.");
            Assert.True(context >= 0, "The card has to keep the context it is asking about.");
            // The risk is the reason someone says no, so it is above the answers where it cannot be approved past.
            Assert.True(risk < allow, "The reason to decide comes before the decision.");
            // The rest qualifies the choice without blocking it, so it sits under the buttons.
            Assert.True(allow < context, "The context comes after the decision.");
            var all = Texts(panel);
            Assert.Contains(all, text => text.StartsWith("Risk ·", StringComparison.Ordinal));
            Assert.Contains(all, text => text.StartsWith("Requested by ·", StringComparison.Ordinal));
            Assert.Contains(all, text => text.StartsWith("Project ·", StringComparison.Ordinal));
            Assert.Contains(all, text => text.StartsWith("Provider ·", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void A_project_on_the_approval_card_is_named_by_its_last_two_segments()
    {
        Assert.Equal("work" + Path.DirectorySeparatorChar + "t-rex", PermissionsView.ProjectLabel("/home/me/work/t-rex"));
        Assert.Equal("work" + Path.DirectorySeparatorChar + "t-rex", PermissionsView.ProjectLabel("/home/me/work/t-rex/"));
        Assert.Equal("No project; one-time approval only", PermissionsView.ProjectLabel(""));
    }

    private static string[] Texts(Control control) =>
        new[] { control }.Concat(control.GetLogicalDescendants().OfType<Control>())
            .Select(item => item switch
            {
                SelectableTextBlock selectable => selectable.Text ?? "",
                TextBlock text => text.Text ?? "",
                _ => ""
            })
            .Where(text => text.Length > 0).ToArray();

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

/// <summary>Work order items 26 and 171: a length of time is set as a length of time, and a date as a date.</summary>
public sealed class HumanUnitsTests
{
    [Fact]
    public void A_time_limit_is_set_in_minutes_and_stored_in_seconds()
    {
        Assert.Equal(1.5m, Trex.Desktop.Pages.SettingsPage.Minutes(90));
        Assert.Equal(5m, Trex.Desktop.Pages.SettingsPage.Minutes(300));
        Assert.Equal(90, Trex.Desktop.Pages.SettingsPage.Seconds(1.5m));
        Assert.Equal(3600, Trex.Desktop.Pages.SettingsPage.Seconds(60m));
        Assert.Equal(45, Trex.Desktop.Pages.SettingsPage.Seconds(Trex.Desktop.Pages.SettingsPage.Minutes(45)));
    }

    [Fact]
    public void A_picked_day_range_covers_both_days()
    {
        var (since, until) = Trex.Desktop.Pages.MemoryPage.DateRange(new DateTime(2026, 1, 15), new DateTime(2026, 1, 20));
        Assert.Equal(new DateTimeOffset(new DateTime(2026, 1, 15)), since);
        Assert.Equal(new DateTimeOffset(new DateTime(2026, 1, 21)), until);
        var (same, sameEnd) = Trex.Desktop.Pages.MemoryPage.DateRange(new DateTime(2026, 1, 15), new DateTime(2026, 1, 15));
        Assert.Equal(new DateTimeOffset(new DateTime(2026, 1, 16)), sameEnd);
        Assert.NotNull(same);
        var (openStart, openEnd) = Trex.Desktop.Pages.MemoryPage.DateRange(null, null);
        Assert.Null(openStart);
        Assert.Null(openEnd);
    }
}
