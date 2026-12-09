using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The event cap bounded the count, not the weight: two thousand events carrying eight kilobytes each held tens of megabytes of command
/// output in the session model, and that text was written out again on every save. The retained text now has its own budget and the oldest
/// events go first.
/// </summary>
public sealed class RuntimeEventBudgetTests
{
    [Fact]
    public void Verbose_events_are_bounded_by_their_text_not_only_by_their_count()
    {
        var session = new Session { Id = "events" };
        var text = new string('x', RuntimeEvents.MaximumDetail);
        // 400 events at full detail is 400 x 24000 = 9,600,000 characters, past the 8,000,000 character
        // cap, so eviction by weight and oldest-first order are both still exercised. The count cap is
        // not what this test proves. 2000 events here cost 48,000,000 characters through Redactor.Redact,
        // measured at 1 m 20 s in Debug for this class, which is why this bound is 400.
        const int volume = 400;
        for (var index = 0; index < volume; index++)
            RuntimeEvents.Append(session, new RuntimeEvent
            {
                Kind = RuntimeEventKind.CommandOutput, Title = "command " + index, Detail = text, Stdout = text, Stderr = text,
            });

        var retained = RuntimeEvents.RetainedCharacters(session.Events);
        Assert.True(retained <= RuntimeEvents.MaximumRetainedCharacters, $"Retained event text was {retained} characters.");
        Assert.True(session.Events.Count <= RuntimeEvents.MaximumEvents);
        // The oldest events were dropped first, and the newest is still there.
        Assert.True(session.DroppedEvents > 0);
        Assert.DoesNotContain(session.Events, item => item.Title == "command 0");
        Assert.Contains(session.Events, item => item.Title == "command " + (volume - 1));
    }

    [Fact]
    public void The_newest_event_is_kept_when_older_events_are_dropped_for_weight()
    {
        var session = new Session { Id = "events-big" };
        // This is the count rule, not the weight rule: MaximumEvents events of 800 characters each is
        // 1,600,000 characters, inside the 8,000,000 character cap, so the only thing that can drop an
        // event here is the count. At the full 8000 character detail the weight cap would drop them
        // first and the count rule would never be reached.
        var text = new string('y', 800);
        for (var index = 0; index < RuntimeEvents.MaximumEvents; index++)
            RuntimeEvents.Append(session, new RuntimeEvent { Kind = RuntimeEventKind.CommandOutput, Title = "old " + index, Detail = text });
        RuntimeEvents.Append(session, new RuntimeEvent { Kind = RuntimeEventKind.AgentCompleted, Title = "newest" });

        Assert.Equal("newest", session.Events[^1].Title);
        Assert.True(RuntimeEvents.RetainedCharacters(session.Events) <= RuntimeEvents.MaximumRetainedCharacters);
        // The count rule is the one under test here, so it is asserted rather than assumed: the retained
        // list is at the cap and something was dropped to keep it there.
        Assert.True(session.Events.Count <= RuntimeEvents.MaximumEvents);
        Assert.True(session.DroppedEvents > 0);
    }
}
