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
/// The Permissions page said "The AI can change files in this project, and asks before anything risky" above a saved approval reading
/// "Project file changes - Always in this project", which means it does not ask. The summary is now read off the saved state.
/// </summary>
public sealed class ProfileStateFromSavedTests
{
    [AvaloniaFact]
    public void The_summary_sentence_follows_the_saved_project_approval()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-profile-state-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            core.Settings.Permissions.WriteProject = true;
            workspace.SetProjectWriteAccess(true);
            var before = Summary(workspace);
            Assert.Equal("The AI can change files in this project, and asks before anything risky.", before);

            core.Settings.Approvals.Saved.Add(new ScopedApproval
            {
                Project = project, Capability = "write-project", Label = "Project file changes", Scope = ApprovalScope.Project,
            });
            var after = Summary(workspace);
            Assert.Equal("The AI can change files in this project without asking each time: you saved that approval for this project.", after);
        }
        finally
        {
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Summary(Workspace workspace) =>
        workspace.Project is null ? "" :
        Trex.Desktop.Pages.PermissionsView.Build(workspace).GetLogicalDescendants().OfType<TextBlock>()
            .Select(block => block.Text ?? "").First(text => text.StartsWith("The AI can change files", StringComparison.Ordinal));
}
