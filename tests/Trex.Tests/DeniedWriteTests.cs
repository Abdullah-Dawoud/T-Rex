using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A person who refuses the file change has decided the request. The run ends as stopped by them, with a sentence that names their decision,
/// never as a failure they caused: telling someone their own answer broke the run is the worst thing a verdict can do.
/// </summary>
public sealed class DeniedWriteTests
{
    [Fact]
    public void Refusing_the_file_change_ends_the_run_as_stopped_not_failed()
    {
        var denied = RequestEngine.DecideStatus(cancelled: false, leaderStatus: "BLOCKED", leaderSucceeded: false, reviewStatus: "",
            recovered: false, productionEvidence: false, taskCount: 1, done: 0, unfinished: 1, providerStarted: true, denied: true);
        var failed = RequestEngine.DecideStatus(cancelled: false, leaderStatus: "BLOCKED", leaderSucceeded: false, reviewStatus: "",
            recovered: false, productionEvidence: false, taskCount: 1, done: 0, unfinished: 1, providerStarted: true);

        Assert.Equal(SessionStatus.Cancelled, denied);
        // The same run without the person's refusal is still a failure, so the rule reads the decision and not the outcome alone.
        Assert.Equal(SessionStatus.Failed, failed);
        Assert.Equal("Stopped by you: you did not allow file changes.", RequestEngine.DenialHeadline);
    }
}
