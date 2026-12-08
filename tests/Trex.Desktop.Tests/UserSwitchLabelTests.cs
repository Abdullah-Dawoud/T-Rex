using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Work order items 12 and 13: the switch rows say what the switch now does to the launched agents.</summary>
public sealed class UserSwitchLabelTests
{
    [Fact]
    public void The_run_commands_row_names_the_agents_it_starts_refusing_commands()
    {
        // This test used to pin the advisory OpenCode sentence ("advisory", "permission.bash"). The switch now reaches OpenCode's own
        // permission rules, so the row says the same thing for every agent that can enforce it.
        var help = Assert.Single(PermissionsView.Items, item => item.Label == "Run commands").Help;
        Assert.Contains("refuse commands", help);
        Assert.Contains("OpenCode", help);
        Assert.DoesNotContain("advisory", help);
    }

    [Fact]
    public void The_mcp_tools_row_says_which_servers_the_approval_covers_and_what_off_does_to_claude_code()
    {
        // Work order item 119.
        var help = Assert.Single(PermissionsView.Items, item => item.Label == "MCP tools").Help;
        Assert.Contains("asks about each call to a tool you connected in T-Rex", help);
        Assert.Contains("follow that agent's own permissions", help);
        Assert.Contains("Off: Claude Code is started without the servers set up in its own settings", help);
    }

    [Fact]
    public void The_can_change_files_row_says_the_agent_is_started_read_only()
    {
        Assert.Contains("read-only mode", AgentsPage.CanChangeFilesHelp);
        Assert.Contains("edits are refused", AgentsPage.CanChangeFilesHelp);
        Assert.DoesNotContain("Off limits this agent to read-only work", AgentsPage.CanChangeFilesHelp);
    }
}
