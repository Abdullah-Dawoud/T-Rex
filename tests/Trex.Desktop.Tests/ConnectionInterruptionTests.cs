using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A provider can drop mid-run and the run can still finish. The failure code stays on the run as a record, so the screen
/// has to read the run's outcome rather than the record: a finished run must not carry an interruption warning or a
/// "Save for later" button for a state that has ended.
/// </summary>
public sealed class ConnectionInterruptionTests
{
    [Fact]
    public void A_run_that_finished_carries_no_interruption_warning()
    {
        Assert.False(HomePage.ConnectionInterruptionIsCurrent(running: false, SessionStatus.Complete, "stream_interrupted"));
        Assert.False(HomePage.ConnectionInterruptionIsCurrent(running: false, SessionStatus.CompleteWithFallback, "stream_interrupted"));
    }

    [Fact]
    public void A_run_that_failed_on_the_connection_keeps_it()
    {
        Assert.True(HomePage.ConnectionInterruptionIsCurrent(running: false, SessionStatus.Failed, "stream_interrupted"));
    }

    [Fact]
    public void A_running_request_is_described_by_its_live_events_not_by_this_line()
    {
        Assert.False(HomePage.ConnectionInterruptionIsCurrent(running: true, SessionStatus.Running, "stream_interrupted"));
    }

    [Fact]
    public void A_failure_that_is_not_the_connection_is_left_to_its_own_message()
    {
        Assert.False(HomePage.ConnectionInterruptionIsCurrent(running: false, SessionStatus.Failed, "provider.quota"));
    }
}
