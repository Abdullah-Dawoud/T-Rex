using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Trex.Desktop.Spino;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class SpinoFloatingWindowTests
{
    private sealed class Floating : SpinoFloatingWindow;

    [AvaloniaFact]
    public void Closing_it_from_outside_hides_it_and_it_can_be_shown_again()
    {
        var window = new Floating();
        var away = 0;
        window.PutAway += () => away++;
        window.Show();
        Assert.True(SpinoFloatingWindow.HidesInsteadOfClosing(false, WindowCloseReason.WindowClosing));
        Assert.False(SpinoFloatingWindow.HidesInsteadOfClosing(true, WindowCloseReason.WindowClosing));
        Assert.False(SpinoFloatingWindow.HidesInsteadOfClosing(false, WindowCloseReason.ApplicationShutdown));
        window.Hide();
        window.Show();
        Assert.True(window.IsVisible);
        window.Close();
    }
}
