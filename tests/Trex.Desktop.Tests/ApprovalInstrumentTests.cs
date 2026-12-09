using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The instrument main asked for after the tester pressed Allow once five times and four took: the log has to say the card was shown, a
/// press arrived, and a decision was written. The tester read three "shown" lines for one card inside 7 ms, because the card is rebuilt on
/// every layout pass, which made any count comparison worthless.
/// </summary>
public sealed class ApprovalInstrumentTests
{
    [AvaloniaFact]
    public void The_shown_line_is_written_once_per_card_however_often_it_is_drawn()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-approval-instrument-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, project);
        try
        {
            PermissionsView.ForgetDrawn();
            var request = new ApprovalRequest("Change files", "Write approve1.txt in this project.", ["Builder"])
            {
                ToolId = "write_file", Capability = "EditProject", Provider = "opencode", Payload = "write approve1.txt",
            };
            var approval = new PendingRuntimeApproval("2dbbcb0009504531a851f5b77f9ed797", request, project, "20261209-072031-cfb580");

            // Three layout passes, as the screen does it.
            PermissionsView.Prompt(workspace, approval);
            PermissionsView.Prompt(workspace, approval);
            PermissionsView.Prompt(workspace, approval);

            var lines = File.ReadAllLines(core.Log.CurrentFile).Where(line => line.Contains("approval_shown")).ToList();
            Assert.Single(lines);
            // And the line carries what a missing press gets asked about: the tool, the scope list and the chat.
            Assert.Contains("write_file", lines[0]);
            Assert.Contains("20261209-072031-cfb580", lines[0]);
            Assert.Contains("Deny", lines[0]);

            // A different approval is a different card, and it gets its own line.
            PermissionsView.Prompt(workspace, approval with { Id = "another-approval" });
            Assert.Equal(2, File.ReadAllLines(core.Log.CurrentFile).Count(line => line.Contains("approval_shown")));
        }
        finally
        {
            workspace.Shutdown();
        }
    }
}
