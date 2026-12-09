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
/// The approval card contradicted itself while the person was deciding: with "For this project" selected in the scope menu, the line beside the facts
/// still read "Applies to this action only." and the line under the menu promised the permission would be kept after a restart. One card, two opposite
/// sentences, before Apply was pressed. The card now reads one sentence per scope, in both places.
/// </summary>
public sealed class ApprovalScopeSentenceTests
{
    [AvaloniaFact]
    public void The_approval_card_states_the_selected_scope_and_never_the_opposite_of_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-scope-sentence-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            var request = new ApprovalRequest("Allow fixture command?", "Run a local fixture command.", ["Fixture"])
            { Risk = ApprovalRisk.WorkspaceWrite, Capability = "task-access:commands;", Provider = "fixture-provider", TaskId = "task-a" };
            var prompt = PermissionsView.Prompt(workspace, new PendingRuntimeApproval(request.DecisionId, request, project, "chat"));
            var window = new Window { Content = prompt };
            window.Show();
            List<string> Texts() => prompt.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();

            // The card opens on "Just this once", and says only that.
            Assert.Contains(PermissionsView.ScopeSentence(ApprovalScope.Once), Texts());
            Assert.DoesNotContain(PermissionsView.ScopeSentence(ApprovalScope.Project), Texts());

            var picker = Assert.Single(prompt.GetLogicalDescendants().OfType<ComboBox>());
            var labels = picker.ItemsSource!.Cast<string>().ToList();
            picker.SelectedIndex = labels.IndexOf("For this project");
            Assert.True(picker.SelectedIndex > 0);

            var after = Texts();
            Assert.Contains(PermissionsView.ScopeSentence(ApprovalScope.Project), after);
            // The sentence that was true for "Just this once" must be gone, not left standing beside the new one.
            Assert.DoesNotContain(PermissionsView.ScopeSentence(ApprovalScope.Once), after);
            Assert.DoesNotContain("Saves this permission for this project, and keeps it after a restart.", string.Join("\n", after));
            window.Close();
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
