using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 116: when a descendant kept the terminal pipe open after the shell exited, the session cancelled its output pumps
/// and then awaited them unconditionally; a read blocked in the operating system ignores cancellation, so the tab never finished closing.
/// </summary>
public sealed class TerminalPumpDrainTests
{
    [Fact]
    public async Task A_pump_blocked_on_a_held_pipe_is_unblocked_by_closing_the_pipe()
    {
        var blocked = new TaskCompletionSource();
        var closed = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await InteractiveTerminalSession.DrainPumpsAsync(blocked.Task, () => { closed = true; blocked.TrySetException(new ObjectDisposedException("pipe")); }, TimeSpan.FromMilliseconds(200));
        Assert.True(closed);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_pump_that_ignores_even_a_closed_pipe_does_not_hold_the_session()
    {
        var never = new TaskCompletionSource();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await InteractiveTerminalSession.DrainPumpsAsync(never.Task, () => { }, TimeSpan.FromMilliseconds(200));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Pumps_that_stop_on_cancellation_do_not_close_the_pipe()
    {
        var closed = false;
        await InteractiveTerminalSession.DrainPumpsAsync(Task.FromCanceled(new CancellationToken(true)), () => closed = true, TimeSpan.FromMilliseconds(200));
        Assert.False(closed);
    }
}
