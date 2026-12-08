using Trex.Core.Orchestration;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The trial box showed "Assigned 0, Completed 0, Finished 0" beside "Tokens used 8226", which reads as the app contradicting
/// itself. Tokens are a fact about cost and the counters are a fact about work, so they are said apart and neither is invented.
/// </summary>
public sealed class AgentUsageTextTests
{
    [Fact]
    public void Tokens_are_never_part_of_the_task_counters()
    {
        var counters = new AgentCounters { TokensUsed = 8226 };
        var tasks = AgentUsageText.Tasks(counters, null);
        Assert.DoesNotContain("token", tasks, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0 assigned", tasks);
    }

    [Fact]
    public void A_call_that_was_not_a_task_is_still_a_recorded_call()
    {
        var text = AgentUsageText.Tokens(3, 8226);
        Assert.Contains("Calls: 3", text);
        Assert.DoesNotContain("assigned", text);
    }

    [Fact]
    public void Tokens_say_they_are_cost_and_not_a_task_count()
    {
        var text = AgentUsageText.Tokens(1, 8226);
        Assert.Contains("8,226", text);
        Assert.Contains("not a task count", text);
        Assert.Contains("calls that were not tasks", text);
    }

    [Fact]
    public void No_reported_usage_shows_nothing_rather_than_a_zero()
    {
        Assert.Equal("", AgentUsageText.Tokens(0, 0));
    }

    [Fact]
    public void A_finished_task_still_reads_as_a_rate()
    {
        var counters = new AgentCounters { Assigned = 2, Completed = 1, Failed = 1, TotalSeconds = 40 };
        var tasks = AgentUsageText.Tasks(counters, 42);
        // The rate and the quota are formatted for the person's culture, so the assertions name the facts rather than the digits.
        Assert.DoesNotContain("no finished task yet", tasks);
        Assert.Contains("of 2 finished tasks", tasks);
        Assert.Contains("(reported by the provider)", tasks);
        Assert.DoesNotContain("unknown (the provider reports none)", tasks);
    }
}
