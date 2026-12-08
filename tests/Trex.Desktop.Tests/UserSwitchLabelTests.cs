using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Work order items 12 and 13, narrowed by the plain-wording pass: each switch row says what the switch does, without agent internals.</summary>
public sealed class UserSwitchLabelTests
{
    [Fact]
    public void The_run_commands_row_says_what_running_commands_means_and_what_off_does()
    {
        // This test used to pin the advisory OpenCode sentence ("advisory", "permission.bash"). The switch now reaches OpenCode's own
        // permission rules, so the row says the same thing for every agent that can enforce it.
        var help = Assert.Single(PermissionsView.Items, item => item.Label == "Run commands").Help;
        Assert.Contains("Agents may run programs such as tests, builds and local servers.", help);
        Assert.Contains("Off: agents cannot run commands.", help);
        Assert.DoesNotContain("permission.bash", help);
    }

    [Fact]
    public void The_mcp_tools_row_says_which_tools_it_covers_and_what_off_does()
    {
        var help = Assert.Single(PermissionsView.Items, item => item.Label == "Use connected tools").Help;
        Assert.Contains("Agents may use the tools you connected.", help);
        Assert.Contains("Off: no connected tools for any agent.", help);
        Assert.DoesNotContain("Claude Code", help);
    }

    [Fact]
    public void The_can_change_files_row_says_the_agent_is_started_read_only()
    {
        Assert.Contains("read-only mode", AgentsPage.CanChangeFilesHelp);
        Assert.Contains("edits are refused", AgentsPage.CanChangeFilesHelp);
        Assert.DoesNotContain("Off limits this agent to read-only work", AgentsPage.CanChangeFilesHelp);
    }
}
