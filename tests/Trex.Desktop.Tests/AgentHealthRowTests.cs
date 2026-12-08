using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The card warns about repeated failures only for a tool that ran. A tool that was never installed has no runs to
/// have failed, so it says not installed, offers Install and makes no health claim at all.
/// </summary>
public sealed class AgentHealthRowTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void The_warning_row_needs_a_tool_that_ran(bool installed, bool healthy, bool expected) =>
        Assert.Equal(expected, AgentsPage.ShowsHealthRow(installed, healthy));
}
