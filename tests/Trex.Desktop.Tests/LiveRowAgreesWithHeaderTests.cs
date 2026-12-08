using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 231: the header and the row under it read the run from two places, so a stalled header could sit above a
/// row that still said "Running". They now read one state.
/// </summary>
public sealed class LiveRowAgreesWithHeaderTests
{
    [Fact]
    public void A_quiet_run_says_so_on_the_row_too()
    {
        Assert.Equal("Running", HomeLiveView.RunningText(stalled: false, TimeSpan.FromSeconds(2)));
        Assert.Equal("No update for 01:04", HomeLiveView.RunningText(stalled: true, TimeSpan.FromSeconds(64)));
    }

    [Fact]
    public void The_running_clock_is_not_added_to_a_quiet_row()
    {
        var view = Read("Pages", "HomeLiveView.cs");
        // The row no longer guards the clock with a separate negation: it hands the stalled flag to RunningText, which
        // renders the quiet line instead of a running clock. That is the property, and the next assertion is the one that holds it.
        Assert.Contains("RunningText(_liveClock.Stalled, _liveClock.QuietFor)", view);
        Assert.Contains("_liveClock.QuietAfter = LiveActivityClock.StallAfter(", view);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
