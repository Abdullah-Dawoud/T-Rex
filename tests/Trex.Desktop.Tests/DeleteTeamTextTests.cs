using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 180: a team was deleted on one click with no confirmation.</summary>
public sealed class DeleteTeamTextTests
{
    [Fact]
    public void The_confirmation_names_the_team_and_what_is_lost()
    {
        var (title, message) = AgentsPage.DeleteTeamText("Builders", active: true);
        Assert.Equal("Delete team Builders?", title);
        Assert.Contains("cannot be restored", message);
        Assert.Contains("team in use", message);
        Assert.DoesNotContain("team in use", AgentsPage.DeleteTeamText("Builders", active: false).Message);
    }
}
