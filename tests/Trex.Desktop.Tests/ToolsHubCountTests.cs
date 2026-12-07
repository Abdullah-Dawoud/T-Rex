using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 162: the Tools hub footer counted every match while the list showed at
/// most the current limit, so it said "137 shown" with 40 cards on screen.
/// </summary>
public sealed class ToolsHubCountTests
{
    [Theory]
    [InlineData(137, 40, "40 of 137 shown")]
    [InlineData(137, 80, "80 of 137 shown")]
    [InlineData(137, 160, "137 shown")]
    [InlineData(40, 40, "40 shown")]
    [InlineData(0, 40, "0 shown")]
    public void The_footer_counts_the_cards_on_screen(int matches, int limit, string expected) =>
        Assert.Equal(expected, ConnectionsPage.CountText(matches, limit));
}
