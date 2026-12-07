using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Tests;

// Work order item 151: every trimmed label got a tooltip repeating its own text, cut or not.
public sealed class TrimmedTooltipTests
{
    private static bool Opens(TextBlock block)
    {
        var opening = new CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent);
        block.RaiseEvent(opening);
        return !opening.Cancel;
    }

    [AvaloniaFact]
    public void A_short_label_has_no_tooltip_and_a_cut_one_does()
    {
        var shortLabel = new TextBlock { Text = "notes.txt" }.Trimmed(400);
        var longLabel = new TextBlock { Text = string.Concat(Enumerable.Repeat("a-very-long-folder-name/", 20)) + "file.txt" }.Trimmed(120);
        var window = new Window { Width = 600, Height = 200, Content = new StackPanel { Children = { shortLabel, longLabel } } };
        try
        {
            window.Show();
            window.UpdateLayout();

            Assert.False(Kit.IsTrimmed(shortLabel));
            Assert.False(Opens(shortLabel));
            Assert.True(Kit.IsTrimmed(longLabel));
            Assert.True(Opens(longLabel));
            Assert.Equal(longLabel.Text, ToolTip.GetTip(longLabel));
        }
        finally { window.Close(); }
    }
}
