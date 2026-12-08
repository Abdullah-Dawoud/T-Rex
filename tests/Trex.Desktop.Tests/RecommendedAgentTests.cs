using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 13: on first run four identical cards each had a primary "Install" button and nothing said which to
/// pick or that one was enough.
/// </summary>
public sealed class RecommendedAgentTests
{
    [Fact]
    public void One_agent_is_marked_recommended_and_the_others_are_not()
    {
        Assert.Equal("Recommended", AgentsPage.RecommendedBadge("claude-code"));
        Assert.Null(AgentsPage.RecommendedBadge("codex"));
        Assert.Null(AgentsPage.RecommendedBadge("antigravity"));
        Assert.Null(AgentsPage.RecommendedBadge("opencode"));
    }

    [Fact]
    public void The_line_above_the_cards_says_one_is_enough()
    {
        Assert.Equal("Install one to start. You can add more later.", AgentsPage.InstallOneLine);
    }
}
