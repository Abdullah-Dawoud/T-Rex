using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 193: the server lists stopped at thirty and fifteen with nothing saying so.</summary>
public sealed class CappedListTests
{
    [AvaloniaFact]
    public void Every_item_can_be_reached()
    {
        var panel = new StackPanel();
        Kit.AddCapped(panel, Enumerable.Range(1, 41).ToList(), 30, i => new TextBlock { Text = "server " + i });

        Assert.Equal(31, panel.Children.Count);
        var more = Assert.IsType<Button>(panel.Children[^1]);
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(41, panel.Children.Count);
        Assert.All(panel.Children, child => Assert.IsType<TextBlock>(child));
    }

    [AvaloniaFact]
    public void A_short_list_has_no_button()
    {
        var panel = new StackPanel();
        Kit.AddCapped(panel, new[] { 1, 2 }, 30, i => new TextBlock());
        Assert.Equal(2, panel.Children.Count);
    }
}
