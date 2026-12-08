using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The fixed column and the stall rule both read the request rather than a single run, and the stall rule follows the
/// person's own limit. These checks drive both without a window.
/// </summary>
public sealed class LiveRequestUsageTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 8, 17, 0, 0, TimeSpan.Zero);

    private static Session Request(params UsageReport?[] runs)
    {
        var session = new Session { CreatedAt = Sent };
        foreach (var usage in runs) session.Runs.Add(new RunRecord { Agent = "claude-code", Usage = usage });
        return session;
    }

    [Fact]
    public void Every_run_that_reported_adds_up_and_a_run_that_reported_nothing_makes_the_total_partial()
    {
        var session = Request(
            new UsageReport { InputTokens = 1000, OutputTokens = 500, CostUsd = 0.10m },
            null,
            new UsageReport { InputTokens = 2000, OutputTokens = 250, CostUsd = 0.20m });
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(400));
        Assert.Equal(3750, usage.Tokens);
        Assert.Equal(3000, usage.InputTokens);
        Assert.Equal(750, usage.OutputTokens);
        Assert.Equal(0.30m, usage.Cost!.Value);
        Assert.True(usage.Partial);
        Assert.Equal(TimeSpan.FromSeconds(400), usage.Elapsed);
        Assert.Equal("9.4", usage.RateText);
    }

    [Fact]
    public void A_request_that_reported_nothing_shows_no_rate_and_no_token_figure()
    {
        var usage = HomeLiveProjection.RequestUsage(Request((UsageReport?)null), Sent.AddSeconds(90));
        Assert.Equal(0, usage.Tokens);
        Assert.Equal("", usage.RateText);
        Assert.Equal("", usage.TokensText);
        Assert.True(usage.Partial);
    }

    [Fact]
    public void The_rate_is_the_average_over_the_whole_request_not_the_last_second()
    {
        var session = Request(new UsageReport { InputTokens = 6000, OutputTokens = 0 });
        var early = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(60));
        var later = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(600));
        Assert.Equal(100, early.TokensPerSecond!.Value, 3);
        Assert.Equal(10, later.TokensPerSecond!.Value, 3);
        // The total only ever goes up; the average is what moves.
        Assert.Equal(6000, later.Tokens);
    }

    [Fact]
    public void A_change_the_session_could_not_compare_is_not_counted_as_zero_lines()
    {
        var session = Request(new UsageReport { InputTokens = 10, OutputTokens = 5 });
        session.Changes.Add(new FileChange { Path = "a.cs", Added = 12, Removed = 3 });
        session.Changes.Add(new FileChange { Path = "b.cs" });
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(10));
        Assert.Equal(12, usage.Added);
        Assert.Equal(3, usage.Removed);
    }

    [Fact]
    public void The_elapsed_time_is_counted_from_the_send()
    {
        var session = Request(new UsageReport { InputTokens = 10, OutputTokens = 5 });
        var usage = HomeLiveProjection.RequestUsage(session, Sent.AddMinutes(6).AddSeconds(40));
        Assert.Equal(TimeSpan.FromMinutes(6) + TimeSpan.FromSeconds(40), usage.Elapsed);
    }

    [Fact]
    public void A_run_is_only_called_stalled_at_the_persons_own_limit()
    {
        var clock = new LiveActivityClock { QuietLimit = TimeSpan.FromMinutes(10) };
        var start = DateTimeOffset.UnixEpoch;
        clock.Work(true, start);
        clock.Work(true, start.AddSeconds(40));
        // Quiet past the default, but the person allowed ten minutes: the surface describes, it does not judge.
        Assert.False(clock.Stalled);
        Assert.Equal(TimeSpan.FromSeconds(40), clock.QuietFor);
        clock.Work(true, start.AddMinutes(11));
        Assert.True(clock.Stalled);
    }

    [Fact]
    public void With_inactivity_monitoring_off_nothing_is_ever_declared_stalled()
    {
        var clock = new LiveActivityClock { MonitorInactivity = false };
        var start = DateTimeOffset.UnixEpoch;
        clock.Work(true, start);
        clock.Work(true, start.AddHours(2));
        Assert.False(clock.Stalled);
        Assert.Equal(TimeSpan.FromHours(2), clock.QuietFor);
    }

    [Fact]
    public void No_limit_at_all_means_no_stall_ever()
    {
        var clock = new LiveActivityClock { QuietLimit = Timeout.InfiniteTimeSpan };
        var start = DateTimeOffset.UnixEpoch;
        clock.Work(true, start);
        clock.Work(true, start.AddHours(5));
        Assert.False(clock.Stalled);
    }
}
