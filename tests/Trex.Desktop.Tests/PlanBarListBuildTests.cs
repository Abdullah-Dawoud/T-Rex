using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

// Work order item 156: while a request ran, every live event rebuilt the task list of a closed plan curtain.
public sealed class PlanBarListBuildTests
{
    private static Session Running(TaskState second) => new()
    {
        Request = "goal", Status = SessionStatus.Running,
        Tasks =
        [
            new() { Id = "t1", Title = "One", State = TaskState.Done },
            new() { Id = "t2", Title = "Two", State = second, Started = DateTimeOffset.UtcNow },
            new() { Id = "t3", Title = "Three", State = TaskState.Queued },
        ],
    };

    [AvaloniaFact]
    public void A_closed_plan_does_not_rebuild_its_list_per_event_and_opening_it_shows_the_latest_plan()
    {
        var bar = new LivePlanBar(id => id);
        for (var i = 0; i < 10; i++) bar.Refresh(Running(i % 2 == 0 ? TaskState.Running : TaskState.Verifying), running: true);
        Assert.True(bar.IsVisible);
        Assert.Equal(0, bar.ListBuilds);

        bar.Toggle();               // open: built once from the latest plan
        Assert.Equal(1, bar.ListBuilds);
        bar.Refresh(Running(TaskState.Done), running: true);
        Assert.Equal(2, bar.ListBuilds); // open and changed: rebuilt
        bar.Refresh(Running(TaskState.Done), running: true);
        Assert.Equal(2, bar.ListBuilds); // open and unchanged: kept
    }

    [AvaloniaFact]
    public void The_open_list_closes_when_the_run_ends_and_does_not_reopen_on_the_next_plan()
    {
        var bar = new LivePlanBar(id => id);
        bar.Refresh(Running(TaskState.Running), running: true);
        bar.Toggle();
        Assert.True(bar.IsExpanded);

        // The run ends: the bar has nothing left to show, so it goes, and the list goes with it rather than staying open over a finished run.
        var done = new Session
        {
            Request = "goal", Status = SessionStatus.Complete,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Done },
                new() { Id = "t2", Title = "Two", State = TaskState.Done },
            ],
        };
        bar.Refresh(done, running: false);
        Assert.False(bar.IsVisible);
        Assert.False(bar.IsExpanded);

        // The next plan arrives: the bar is back, and the list is not open on it until the person opens it.
        bar.Refresh(Running(TaskState.Running), running: true);
        Assert.True(bar.IsVisible);
        Assert.False(bar.IsExpanded, "the list came back open on a new plan that the person never opened");
    }

    [AvaloniaFact]
    public void A_plan_on_an_interrupted_record_reads_Interrupted_and_not_work_left()
    {
        // The restarted chat: header, column and card all said Interrupted while this line read "Plan · 0 of 1 done · 1 left" like a run in progress.
        var session = Running(TaskState.Queued);
        session.Status = Trex.Core.Sessions.SessionStatus.Interrupted;
        var bar = new LivePlanBar(id => id);
        bar.Refresh(session, running: false);
        Assert.True(bar.IsVisible);
        Assert.StartsWith("Plan · Interrupted", bar.SummaryText);
        Assert.DoesNotContain("left", bar.SummaryText);
        Assert.DoesNotContain("Planning", bar.ActiveText);
    }

    [AvaloniaFact]
    public void A_finished_run_never_says_it_is_planning_the_next_step()
    {
        // The engine's running flag outlives the run by the time it takes to wind down. The bar read that flag, so a run
        // that had already finished showed "Planning the next step…" under a header saying "Finished in 1m 0s".
        var bar = new LivePlanBar(id => id);
        var finished = new Session
        {
            Request = "goal", Status = SessionStatus.Complete,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Done },
                new() { Id = "t3", Title = "Three", State = TaskState.Queued },
            ],
        };
        bar.Refresh(finished, running: true);
        Assert.Equal("", bar.ActiveText);
        Assert.Equal("Plan · 1 of 2 done · 1 left", LivePlanBar.SummaryLine(Trex.Core.Sessions.PlanSnapshot.Build(finished)));

        // And a run that really is going still says what it is doing.
        var live = Running(TaskState.Running);
        bar.Refresh(live, running: true);
        Assert.StartsWith("Now: ", bar.ActiveText);
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_run_that_ended_by_stop_or_denial_is_never_waiting_or_planning(bool engineFlagStillSet, bool cardStillOpen)
    {
        // The tester's frames: "Waiting for you" under "Stopped by you after 11 s", and "Planning the next step..." after a denial. The strip read the
        // engine's running flag and the open-card flag, both of which outlive the run, instead of the record's own status.
        foreach (var denied in new[] { false, true })
        {
            var session = Running(TaskState.Queued);
            session.Status = SessionStatus.Cancelled;
            session.EndedByDenial = denied;
            var bar = new LivePlanBar(id => id);
            bar.Refresh(session, running: engineFlagStillSet, awaiting: cardStillOpen);
            Assert.DoesNotContain("Planning", bar.ActiveText);
            Assert.DoesNotContain("Waiting", bar.ActiveText);
        }
    }
}
