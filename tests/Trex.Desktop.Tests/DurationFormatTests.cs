using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public class DurationFormatTests
{
    [Theory]
    [InlineData(0, "0s")]
    [InlineData(59, "59s")]
    [InlineData(60, "1m 0s")]
    [InlineData(80, "1m 20s")]
    [InlineData(3599, "59m 59s")]
    [InlineData(3660, "1h 1m")]
    public void Duration_reads_minutes_from_sixty_seconds(double seconds, string expected) =>
        Assert.Equal(expected, TaskContributionProjection.Duration(seconds));

    [Theory]
    [InlineData(4.5, "4.5s")]
    [InlineData(80, "1m 20s")]
    [InlineData(119.9, "1m 59s")]
    public void Precise_keeps_decimals_only_under_a_minute(double seconds, string expected) =>
        Assert.Equal(expected, TaskContributionProjection.Precise(seconds));
}
