using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The composer banner may only speak for a run the connection ended. It used to speak for any last run that carried a
/// transport code, so a run that finished, whose attempt had been interrupted and retried, offered to save the message
/// for later under "Provider connection interrupted".
/// </summary>
public sealed class ConnectionBannerStateTests
{
    private static Session With(SessionStatus status, string outcome, string code) => new()
    {
        Request = "goal", Status = status,
        Runs = [new RunRecord { Agent = "OpenCode", Outcome = outcome, ProviderFailureCode = code }],
    };

    [Fact]
    public void A_finished_run_never_shows_the_banner_however_its_attempts_went()
    {
        var session = With(SessionStatus.Complete, nameof(RunOutcome.Ok), "stream_interrupted");
        Assert.Null(HomePage.ConnectionEndedRun(session));
    }

    [Fact]
    public void A_genuinely_interrupted_run_still_shows_it()
    {
        var session = With(SessionStatus.Interrupted, nameof(RunOutcome.Failed), "stream_interrupted");
        Assert.NotNull(HomePage.ConnectionEndedRun(session));
        Assert.Equal("Provider connection interrupted · Your work is saved.",
            ProviderConnectionStatus.Describe(HomePage.ConnectionEndedRun(session)!));
    }

    [Fact]
    public void A_run_that_never_started_never_shows_it()
    {
        var session = With(SessionStatus.StartFailed, nameof(RunOutcome.StartFailed), "endpoint_unreachable");
        Assert.Null(HomePage.ConnectionEndedRun(session));
    }

    [Fact]
    public void A_run_the_person_stopped_never_shows_it()
    {
        var session = With(SessionStatus.Cancelled, nameof(RunOutcome.Cancelled), "stream_interrupted");
        Assert.Null(HomePage.ConnectionEndedRun(session));
    }
}
