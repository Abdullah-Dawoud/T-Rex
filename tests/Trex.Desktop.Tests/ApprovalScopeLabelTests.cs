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
            // Every answer is its own button on the card; nothing is behind a second press.
            var names = prompt.GetLogicalDescendants().OfType<Button>().Select(button => AutomationProperties.GetName(button) ?? "").ToArray();
            Assert.Equal(["Allow once", "Allow for this task", "Allow for this chat", "Always for this project", "Always for this agent", "Deny"], names);
            Assert.Empty(prompt.GetLogicalDescendants().OfType<ComboBox>());
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
