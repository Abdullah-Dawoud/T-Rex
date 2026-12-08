using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 4.4: the sessions page flattened the timeline to a time and a sentence, so the kind of every line and the task it
/// belonged to were dropped on the way to the screen.
/// </summary>
public sealed class SessionTimelineTests
{
    [Fact]
    public void The_timeline_keeps_every_entry_and_groups_it_by_the_task_that_produced_it()
    {
        var timeline = new List<TimelineEntry>
        {
            new() { Kind = TimelineKind.Start, Text = "Started", TaskId = "task-1" },
            new() { Kind = TimelineKind.Warning, Text = "Provider connection interrupted", TaskId = "task-1" },
            new() { Kind = TimelineKind.Fallback, Text = "Handoff to claude", TaskId = "task-2" },
            new() { Kind = TimelineKind.Done, Text = "Finished" },
        };

        var groups = SessionsPage.TimelineByTask(timeline);

        Assert.Equal(new[] { "task-1", "task-2", "Whole request" }, groups.Select(group => group.Task));
        Assert.Equal(4, groups.Sum(group => group.Entries.Count));
        Assert.Equal(TimelineKind.Warning, groups[0].Entries[1].Kind);
        Assert.Equal("task-1", groups[0].Entries[1].TaskId);
    }

    [Fact]
    public void Failed_warning_and_fallback_stand_apart_from_info_and_done()
    {
        Assert.Equal(Tone.Danger, SessionsPage.TimelineTone(TimelineKind.Failed));
        Assert.Equal(Tone.Warning, SessionsPage.TimelineTone(TimelineKind.Warning));
        Assert.Equal(Tone.Warning, SessionsPage.TimelineTone(TimelineKind.Fallback));
        Assert.Equal(Tone.Neutral, SessionsPage.TimelineTone(TimelineKind.Info));
        Assert.Equal(Tone.Success, SessionsPage.TimelineTone(TimelineKind.Done));
    }
}
