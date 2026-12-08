using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The trial box showed tokens for an agent with no recorded run. The cause was that usage was recorded for every invocation while the
/// counters only counted tasks, so a call that was not a task left no trace of itself. One model now records the call and its cost
/// together, and a call is never counted as an assignment.
/// </summary>
public sealed class AgentLedgerCallTests
{
    [Fact]
    public void A_call_that_was_not_a_task_records_the_call_and_its_tokens()
    {
        var ledger = new AgentLedger();
        ledger.Called("opencode", new UsageReport { InputTokens = 8000, OutputTokens = 226 });
        var counters = ledger.Counters("opencode");
        Assert.Equal(1, counters.Calls);
        Assert.Equal(8226, counters.TokensUsed);
        Assert.Equal(0, counters.Assigned);
        Assert.Equal(0, counters.Finished);
        Assert.Null(counters.SuccessRate);
    }

    [Fact]
    public void A_call_with_no_reported_usage_still_counts_as_a_call()
    {
        var ledger = new AgentLedger();
        ledger.Called("opencode", null);
        Assert.Equal(1, ledger.Counters("opencode").Calls);
        Assert.Equal(0, ledger.Counters("opencode").TokensUsed);
    }

    [Fact]
    public void Task_counters_and_calls_stay_separate()
    {
        var ledger = new AgentLedger();
        ledger.Assigned("opencode", retry: false);
        ledger.Called("opencode", new UsageReport { InputTokens = 10 });
        ledger.Finished("opencode", success: true, seconds: 12);
        var counters = ledger.Counters("opencode");
        Assert.Equal(1, counters.Assigned);
        Assert.Equal(1, counters.Finished);
        Assert.Equal(1, counters.Calls);
        Assert.Equal(12, counters.TotalSeconds);
    }
}
