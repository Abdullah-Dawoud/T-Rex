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
        for (var index = 0; index < RuntimeEvents.MaximumEvents; index++)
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
        Assert.Contains(session.Events, item => item.Title == "command " + (RuntimeEvents.MaximumEvents - 1));
    }

    [Fact]
    public void The_newest_event_is_kept_when_older_events_are_dropped_for_weight()
    {
        var session = new Session { Id = "events-big" };
        var text = new string('y', RuntimeEvents.MaximumDetail);
        for (var index = 0; index < RuntimeEvents.MaximumEvents; index++)
            RuntimeEvents.Append(session, new RuntimeEvent { Kind = RuntimeEventKind.CommandOutput, Title = "old " + index, Detail = text });
        RuntimeEvents.Append(session, new RuntimeEvent { Kind = RuntimeEventKind.AgentCompleted, Title = "newest" });

        Assert.Equal("newest", session.Events[^1].Title);
        Assert.True(RuntimeEvents.RetainedCharacters(session.Events) <= RuntimeEvents.MaximumRetainedCharacters);
    }
}
