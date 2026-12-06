using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Work order items 12 and 13: the switch rows say what the switch now does to the launched agents.</summary>
public sealed class UserSwitchLabelTests
{
    [Fact]
    public void The_run_commands_row_says_the_switch_is_advisory_for_opencode_and_names_its_setting()
    {
        var help = Assert.Single(PermissionsView.Items, item => item.Label == "Run commands").Help;
        Assert.Contains("refuse commands", help);
        Assert.Contains("OpenCode", help);
        Assert.Contains("advisory", help);
        Assert.Contains("permission.bash", help);
    }

    [Fact]
    public void The_can_change_files_row_says_the_agent_is_started_read_only()
    {
        Assert.Contains("read-only mode", AgentsPage.CanChangeFilesHelp);
        Assert.Contains("edits are refused", AgentsPage.CanChangeFilesHelp);
        Assert.DoesNotContain("Off limits this agent to read-only work", AgentsPage.CanChangeFilesHelp);
    }
}
