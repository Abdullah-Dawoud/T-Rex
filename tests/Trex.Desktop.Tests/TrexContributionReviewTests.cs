using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexContributionReviewTests
{
    [Fact]
    public void Latest_recorded_fallback_state_survives_wall_clock_reversal()
    {
        var now = DateTimeOffset.UtcNow;
        var session = new Session { Runs = [
            new() { RunId = "failed-first", Agent = "Engineer", At = now, Outcome = "Failed" },
            new() { RunId = "recovered-later", Agent = "Engineer", At = now.AddMinutes(-10), Outcome = "Ok" }] };
        Assert.Equal("Completed", Assert.Single(TaskContributionProjection.Build(session).Participants).State);
    }
}
