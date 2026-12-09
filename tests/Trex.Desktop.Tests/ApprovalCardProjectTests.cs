using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The approval card for a chat without a project named its T-Rex-owned folder as the project: "Project · workspaces/82494b11003e442eb2103e4680baf60d",
/// a 32-character id where a person expects a name, above two absolute paths. The person is being asked to approve a write, so the card has to
/// say where it lands in words they can read.
/// </summary>
public sealed class ApprovalCardProjectTests
{
    private static ApprovalRequest Request(string payload) => new("Change files", "Write a file in this folder.", ["Builder"])
    {
        ToolId = "write_file", Capability = "EditProject", Payload = payload,
    };

    [AvaloniaFact]
    public void A_chat_without_a_project_does_not_name_its_own_folder_as_the_project()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-approval-project-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, null);
        try
        {
            // The folder a projectless chat really runs in: the app creates it exactly this way.
            var folder = ConversationWorkspace.GetOrCreate(core.Platform.Paths.DataRoot);
            // The payload the real card carried: a write into the chat's own folder under home, which the card printed in full.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var payloadPath = Path.Combine(home, ".local", "share", "trex", "workspaces", "82494b11003e442eb2103e4680baf60d", "z9.txt");
            var approval = new PendingRuntimeApproval("approval-projectless", Request($"write {payloadPath}"), folder, "chat-projectless");
            var card = PermissionsView.Prompt(workspace, approval);
            var texts = card.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();

            // The label the defect was: the folder id, printed as the project.
            Assert.Contains("Project · No project", texts);
            // The project line names no folder at all, least of all a 32-character id.
            Assert.DoesNotContain(texts, text => text.StartsWith("Project · ", StringComparison.Ordinal) && text != "Project · No project");
            // And the exact action no longer prints an absolute home path.
            Assert.DoesNotContain(texts, text => text.Contains(home));
            // Nor is the chat's own folder offered as a target: a 32-character id tells the person nothing.
            Assert.DoesNotContain(texts, text => text.StartsWith("Target · ", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("z9.txt"));
        }
        finally
        {
            workspace.Shutdown();
        }
    }

    [AvaloniaFact]
    public void A_card_with_an_empty_project_has_no_target_line_and_one_project_reading()
    {
        // The tester's card: header said "No project" while a Target line still printed the workspace path, because the Target test only
        // counted an owned folder as projectless and an empty project slipped past it. One value now drives both lines.
        var root = Path.Combine(Path.GetTempPath(), "trex-approval-empty-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, null);
        try
        {
            var request = new ApprovalRequest("Allow agents to change files?", "The plan changes files in a temporary workspace folder.", ["OpenCode"])
            { Capability = "write-project", Risk = ApprovalRisk.WorkspaceWrite, Target = Path.Combine(core.Platform.Paths.DataRoot, "workspaces", "a3c5628264dc4ad19673bd96efd68325"), Payload = "write-project x" };
            var card = PermissionsView.Prompt(workspace, new PendingRuntimeApproval("approval-empty", request, "", "chat-empty"));
            var texts = card.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.DoesNotContain(texts, text => text.StartsWith("Target · ", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.StartsWith("Project · No project", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, text => text.Contains("a3c5628264dc4ad19673bd96efd68325"));
        }
        finally { workspace.Shutdown(); }
    }

    [Fact]
    public void A_real_project_still_names_its_last_two_segments()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-approval-real-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var project = Path.Combine(root, "work", "trex-demo");
        Directory.CreateDirectory(project);
        Assert.Equal("work/trex-demo".Replace('/', Path.DirectorySeparatorChar), PermissionsView.ProjectLabel(project, core.Platform.Paths.DataRoot));
        Assert.Equal("No project; one-time approval only", PermissionsView.ProjectLabel("", core.Platform.Paths.DataRoot));
    }
}
