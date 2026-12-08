using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>A tool card's state badge says the whole state. It used to be cut at 28 characters ("Available for files/projects…").</summary>
public sealed class ToolStatusBadgeTests
{
    private const string Long = "Available for files/projects; no live app control";

    [AvaloniaFact]
    public void A_long_state_is_stated_whole_and_wraps_instead_of_being_cut()
    {
        var pill = ConnectionsPage.StatusPill(Long, Tone.Success);
        var label = Assert.Single(pill.GetLogicalDescendants().OfType<TextBlock>());
        Assert.Equal(Long, label.Text);
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, label.TextWrapping);
        Assert.Equal(Long, ToolTip.GetTip(pill));
    }

    [Fact]
    public void A_long_state_takes_its_own_line_and_a_short_one_stays_beside_the_name()
    {
        Assert.True(ConnectionsPage.StatusNeedsOwnLine(Long));
        Assert.False(ConnectionsPage.StatusNeedsOwnLine("Needs attention"));
        Assert.False(ConnectionsPage.StatusNeedsOwnLine("Connected"));
    }
}
