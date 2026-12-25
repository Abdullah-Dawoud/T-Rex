using Avalonia.Threading;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Waits for what a test is about to look at, however long the computer needs, instead of a fixed pause: a pause that is long enough here is
/// too short on a busy build machine, and the same code then passes on one run and fails on the next.
/// </summary>
internal static class Eventually
{
    public static async Task Async(Func<bool> condition, string expected, int seconds = 30)
    {
        var until = Environment.TickCount64 + seconds * 1000L;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            Assert.True(Environment.TickCount64 < until, $"Waited {seconds} seconds, but not: {expected}.");
            await Task.Delay(25);
        }
    }
}
