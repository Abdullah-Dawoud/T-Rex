using System.Net.NetworkInformation;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The cached network answer counted "unknown" as online and was refreshed only by operating-system events, so a missed event left a
/// stale answer for the rest of the session. An unknown network is not online now, and a periodic recheck corrects the cache.
/// </summary>
public sealed class NetworkCacheTests
{
    [Fact]
    public void An_unknown_network_is_not_online()
    {
        var cache = new Workspace.NetworkCache(() => false, TimeSpan.FromMinutes(1));

        Assert.False(cache.IsAvailable());
    }

    [Fact]
    public void The_first_answer_comes_from_a_real_probe()
    {
        var cache = new Workspace.NetworkCache(() => true, TimeSpan.FromMinutes(1));

        Assert.True(cache.IsAvailable());
    }

    [Fact]
    public void A_fresh_answer_is_not_probed_again()
    {
        var probes = 0;
        var cache = new Workspace.NetworkCache(() => { probes++; return true; }, TimeSpan.FromMinutes(1));

        cache.IsAvailable();
        cache.IsAvailable();
        cache.IsAvailable();

        Assert.Equal(1, probes);
    }

    [Fact]
    public void A_recheck_corrects_an_answer_the_events_missed()
    {
        var online = false;
        var cache = new Workspace.NetworkCache(() => online, TimeSpan.FromMinutes(10));
        Assert.False(cache.IsAvailable());

        online = true;
        Assert.False(cache.IsAvailable()); // still the cached answer, not a guess
        cache.Recheck();
        Assert.True(cache.IsAvailable());
    }

    [Fact]
    public void A_probe_that_throws_counts_as_offline()
    {
        var cache = new Workspace.NetworkCache(() => throw new NetworkInformationException(), TimeSpan.FromMinutes(1));

        Assert.False(cache.IsAvailable());
    }

    [Fact]
    public void An_answer_the_operating_system_reports_is_used_as_it_is()
    {
        var probes = 0;
        var cache = new Workspace.NetworkCache(() => { probes++; return true; }, TimeSpan.FromMinutes(1));

        cache.Set(false);

        Assert.False(cache.IsAvailable());
        Assert.Equal(0, probes);
    }
}
