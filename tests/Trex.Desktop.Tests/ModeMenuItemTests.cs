using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 4 from the composer batch: in the mode popup the Auto option, which is the one a person is usually on, was
/// the only one that ran off the edge and was cut mid-word with no ellipsis. The option a person is on must be readable.
/// </summary>
public sealed class ModeMenuItemTests
{
    [AvaloniaFact]
    public void The_mode_popup_wraps_its_longest_option_instead_of_clipping_it()
    {
        var item = HomePage.ModeItem("Auto: T-Rex decides whether to answer, plan or do the work", selected: true, () => { });
        var label = Assert.IsAssignableFrom<TextBlock>(item.Header);
        Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
        Assert.Equal("Auto: T-Rex decides whether to answer, plan or do the work", label.Text);
        Assert.True(item.IsChecked);
    }
}
