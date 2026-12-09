using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A run that took 17 seconds of work and 5 minutes of the person deciding read "Completed in 5 min 50 s" in the header and "Finished 05:50" in the
/// column: a person concludes the machine took six minutes to write one line. The displayed duration is working time (the ledger's Waiting and Paused
/// phases are out of it), and one value feeds the header, the column and the disclosure.
/// </summary>
public sealed class WorkingTimeTests
{
    private static readonly DateTimeOffset Sent = new(2026, 12, 9, 5, 0, 0, TimeSpan.Zero);

    private static Session Approved()
    {
        var session = new Session { CreatedAt = Sent };
        session.Runs.Add(new RunRecord { At = Sent, Seconds = 350 });
        session.Timing = new TaskTimingLedger { StartedAt = Sent, LastObservedAt = Sent.AddSeconds(350), CompletedAt = Sent.AddSeconds(350),
            PhaseSeconds = new() { [TaskTimingPhase.Active] = 17, [TaskTimingPhase.Waiting] = 333 } };
        return session;
    }

    [Fact]
    public void Time_spent_waiting_on_the_person_is_not_in_the_duration()
    {
        var usage = HomeLiveProjection.RequestUsage(Approved(), Sent.AddSeconds(400));
        Assert.Equal(17, usage.Elapsed.TotalSeconds, 0.5);
        Assert.Equal(333, usage.Waited.TotalSeconds, 0.5);
    }

    [Fact]
    public void The_header_and_the_column_read_the_same_working_value()
    {
        var session = Approved();
        var snapshot = HomeLiveProjection.Build(session, false);
        Assert.Equal(HomeLiveProjection.RequestUsage(session, Sent.AddSeconds(400)).Elapsed, snapshot.Usage.Elapsed);
        // The header's "Completed in" comes from that Usage.Elapsed (LiveActivityHeader._doneIn), not from a second clock.
        Assert.Equal(17, snapshot.Usage.Elapsed.TotalSeconds, 0.5);
    }
}
