using Trex.Core.Agents;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Item 201: a conversation started weeks ago and used today was left out of the usage totals.</summary>
public class UsageLastActivityTests
{
    [Fact]
    public void An_old_conversation_used_today_counts_today()
    {
        using var sandbox = new Sandbox("usage-last-activity");
        var sessions = sandbox.Core().Sessions;
        var now = DateTimeOffset.Now;
        var old = new Session { CreatedAt = now.AddDays(-21), Agents = ["Codex"] };
        old.Usage["codex"] = new UsageReport { InputTokens = 100, OutputTokens = 20, Source = "Codex" };
        sessions.Save(old);
        var saved = sessions.List().Single(item => item.Id == old.Id);
        Assert.True(saved.UpdatedAt.LocalDateTime.Date == now.LocalDateTime.Date, "Saving records the time of use.");

        var usage = UsageLedger.For(sessions, "codex", "Codex", now: now);
        Assert.Equal(1, usage.RequestsToday);
        Assert.Equal(100, usage.Today?.InputTokens);
    }

    [Fact]
    public void Last_activity_is_the_later_time() =>
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(2), UsageLedger.LastActivity(DateTimeOffset.UnixEpoch.AddDays(2), DateTimeOffset.UnixEpoch));
}
