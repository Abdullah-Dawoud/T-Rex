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
/// Work order item 24: the scope option that allows the request once was labelled "Ask every time", which reads like the refusal.
/// It now says it allows, the refusal is the Deny button, and the scope mapping is unchanged.
/// </summary>
public sealed class ApprovalScopeLabelTests
{
    [AvaloniaFact]
    public void No_allow_option_reads_like_a_refusal_and_Deny_is_the_refusal()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-scope-labels-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            var request = new ApprovalRequest("Allow fixture command?", "Run a local fixture command.", ["Fixture"])
            { Risk = ApprovalRisk.WorkspaceWrite, Capability = "task-access:commands;", Provider = "fixture-provider", TaskId = "task-a" };
            var prompt = PermissionsView.Prompt(workspace, new PendingRuntimeApproval(request.DecisionId, request, project, "chat"));
            var window = new Window { Content = prompt };
            window.Show();
            var picker = Assert.Single(prompt.GetLogicalDescendants().OfType<ComboBox>());
            var labels = picker.ItemsSource!.Cast<string>().ToArray();

            // Finding 8 removed "Allow once and ask again next time": it allowed the request while reading like a refusal.
            Assert.DoesNotContain("Allow once and ask again next time", labels);
            // The picker names a scope, not a verb: "Just this once", "For this task", "For this chat", "For this project",
            // "For this provider, in this project". Each choice still has to say how long it lasts, and none may read as a refusal.
            Assert.All(labels, label => Assert.True(label == "Just this once" || label.StartsWith("For this", StringComparison.Ordinal), label));
            Assert.DoesNotContain("Ask every time", labels);
            // Two buttons answer the card; the scope list is behind "More choices".
            Assert.Contains(prompt.GetLogicalDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Deny");
            Assert.Contains(prompt.GetLogicalDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Allow once");
            Assert.Contains(prompt.GetLogicalDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "More choices");
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
