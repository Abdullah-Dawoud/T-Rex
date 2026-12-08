using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 153: closing the window during a running request stopped the work without asking, while the
/// update path asks the same question. The close is now held once so the reader can decide.
/// </summary>
public sealed class CloseWhileRunningTests
{
    [Fact]
    public void A_running_request_holds_the_close_until_it_is_confirmed()
    {
        Assert.True(MainWindow.ShouldAskBeforeClosing(running: true, closeConfirmed: false));
        Assert.False(MainWindow.ShouldAskBeforeClosing(running: true, closeConfirmed: true));
        Assert.False(MainWindow.ShouldAskBeforeClosing(running: false, closeConfirmed: false));
        Assert.False(MainWindow.ShouldAskBeforeClosing(running: false, closeConfirmed: true));
    }
}
