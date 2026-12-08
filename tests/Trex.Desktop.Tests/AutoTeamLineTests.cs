using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 9: "Auto team — Using: Design, Research" arrived as a toast on every single send and covered the
/// corner of the chat. The chosen team is now a line in the live work header.
/// </summary>
public sealed class AutoTeamLineTests
{
    [Fact]
    public void The_chosen_teams_are_one_line_under_the_state()
    {
        Assert.Equal("Auto team · Design, Research", LiveActivityHeader.TeamLine("Design, Research"));
        Assert.Equal("", LiveActivityHeader.TeamLine(""));
    }

    [Fact]
    public void Sending_no_longer_raises_a_team_toast()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var workspace = File.ReadAllText(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Workspace.cs"));
        Assert.DoesNotContain("Toast(\"Auto team\"", workspace);
        Assert.Contains("AutoTeamLabel", workspace);
    }
}
