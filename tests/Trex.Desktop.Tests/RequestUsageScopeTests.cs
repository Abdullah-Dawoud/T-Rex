using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The stats column sits beside one run's summary, so its totals are the request on screen, not the whole chat. A session
/// is the chat: counting every run it ever made showed a failed run carrying the previous run's tokens and a clock running
/// from the chat's creation.
/// </summary>
public sealed class RequestUsageScopeTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_totals_are_the_request_on_screen_not_the_chat()
    {
        var session = new Session { CreatedAt = Now.AddMinutes(-40) };
        session.Runs.Add(new RunRecord { At = Now.AddMinutes(-30), Seconds = 12, Usage = new UsageReport { InputTokens = 1000, OutputTokens = 100 } });
        session.CurrentRequestStartedAt = Now.AddMinutes(-2);
        session.Runs.Add(new RunRecord { At = Now.AddMinutes(-2), Seconds = 14.6, Usage = new UsageReport { InputTokens = 8000, OutputTokens = 176 } });

        var usage = HomeLiveProjection.RequestUsage(session, Now);

        Assert.Equal(8176, usage.Tokens);
        Assert.Equal(TimeSpan.FromSeconds(14.6), usage.Elapsed);
    }

    [Fact]
    public void A_request_that_recorded_nothing_shows_nothing_rather_than_the_last_request_s_numbers()
    {
        var session = new Session { CreatedAt = Now.AddMinutes(-40) };
        session.Runs.Add(new RunRecord { At = Now.AddMinutes(-30), Seconds = 12, Usage = new UsageReport { InputTokens = 9000, OutputTokens = 400 } });
        session.CurrentRequestStartedAt = Now.AddMinutes(-1);
        session.Runs.Add(new RunRecord { At = Now.AddMinutes(-1), Seconds = 0 });

        var usage = HomeLiveProjection.RequestUsage(session, Now);

        Assert.Equal(0, usage.Tokens);
        Assert.Equal(TimeSpan.FromMinutes(1), usage.Elapsed);
    }
}
