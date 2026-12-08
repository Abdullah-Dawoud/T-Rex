using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The header action names what it sets up and never prints a count. The checklist heading two rows below already counts the missing
/// items, so a number in the button was the only other figure on the page and read as a second, contradicting count of the same thing.
/// </summary>
public sealed class TeamsHeaderActionTests
{
    [Fact]
    public void One_missing_item_is_named()
    {
        Assert.Equal("Set up Provider", TeamsPage.SetUpActionLabel(["Provider"]));
    }

    [Fact]
    public void The_badge_counts_blocking_items_and_does_not_say_required_again()
    {
        Assert.Equal("1 item blocks this team", TeamsPage.ReadinessLine(1));
        Assert.Equal("6 items block this team", TeamsPage.ReadinessLine(6));
        Assert.DoesNotContain("required", TeamsPage.ReadinessLine(6));
    }

    [Fact]
    public void Several_missing_items_are_not_counted()
    {
        var label = TeamsPage.SetUpActionLabel(["Provider", "Git", "Node.js"]);

        Assert.Equal("Set up what this team needs", label);
        Assert.False(label.Any(char.IsDigit));
    }
}
