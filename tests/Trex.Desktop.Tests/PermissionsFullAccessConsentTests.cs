using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The Full Access switch on the Permissions page, and the sentence beside it. Two things are pinned here: the reason the switch cannot be
/// pressed is the same value that decides whether it can be pressed, so the button and the sentence cannot disagree; and the consequence list
/// comes from one string that the trust prompt, the confirmation and the row all read, so no door into the grant describes it differently.
/// </summary>
public sealed class PermissionsFullAccessConsentTests
{
    private static ProjectProfile Project(bool allowWrites = true) => new() { Path = "/tmp/project", AllowWrites = allowWrites };

    private static TrexSettings Settings(ApprovalMode mode = ApprovalMode.Smart, bool writeProject = true) => new()
    {
        Approvals = new ApprovalPolicy { Mode = mode },
        Permissions = new PermissionSettings { WriteProject = writeProject },
    };

    [Fact]
    public void Nothing_in_the_way_leaves_no_reason_and_the_switch_can_be_pressed()
    {
        Assert.Equal("", PermissionsView.FullAccessReason(Project(), Settings(), safeMode: false));
    }

    [Fact]
    public void Ask_every_time_names_the_blocker_and_the_way_to_clear_it()
    {
        var reason = PermissionsView.FullAccessReason(Project(), Settings(ApprovalMode.AskEveryTime), safeMode: false);

        Assert.Contains("ask every time", reason);
        Assert.Contains("another approval option", reason);
    }

    [Fact]
    public void Safe_mode_names_the_restart()
    {
        Assert.Contains("Restart T-Rex normally", PermissionsView.FullAccessReason(Project(), Settings(), safeMode: true));
    }

    [Fact]
    public void Write_project_files_off_names_the_switch_to_turn_on()
    {
        Assert.Contains("Write project files", PermissionsView.FullAccessReason(Project(), Settings(writeProject: false), safeMode: false));
    }

    [Fact]
    public void A_read_only_project_names_what_to_change()
    {
        Assert.Contains("read-only", PermissionsView.FullAccessReason(Project(allowWrites: false), Settings(), safeMode: false));
    }

    [Fact]
    public void No_project_says_to_open_one()
    {
        Assert.Equal("Open a project first.", PermissionsView.FullAccessReason(null, Settings(), safeMode: false));
    }

    [Fact]
    public void The_sentence_beside_the_button_promises_then_names_what_it_costs()
    {
        Assert.StartsWith("Let the AI work here without asking each time.", PermissionsView.FullAccessRowHelp);
        Assert.Contains(FullAccessPolicy.GrantConsequences, PermissionsView.FullAccessRowHelp);
        Assert.Contains("any command or script", PermissionsView.FullAccessRowHelp);
        Assert.Contains("use the network", PermissionsView.FullAccessRowHelp);
        Assert.Contains("own sandbox or permission checks off", PermissionsView.FullAccessRowHelp);
    }

    [Fact]
    public void The_trust_prompt_the_confirmation_and_the_row_read_one_consequence_list()
    {
        Assert.Contains(FullAccessPolicy.GrantConsequences, HomePage.TrustBannerDetail);
        Assert.Contains(FullAccessPolicy.GrantConsequences, Workspace.FullAccessConfirmation);
        Assert.Contains(FullAccessPolicy.GrantConsequences, PermissionsView.FullAccessRowHelp);
    }
}
