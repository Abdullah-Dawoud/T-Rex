using Xunit;

namespace Trex.Desktop.Tests;

// Work order item 154: the leader's answer to a steering message ran with no catch, so a failure vanished.
public sealed class SteerAnswerFailureTests
{
    [Fact]
    public async Task A_failing_answer_is_returned_as_a_failure_and_a_cancelled_one_is_quiet()
    {
        var failed = await Workspace.SteerAnswer(() => Task.FromException<string?>(new ObjectDisposedException("run")));
        Assert.Null(failed.Answer);
        Assert.IsType<ObjectDisposedException>(failed.Failure);

        var cancelled = await Workspace.SteerAnswer(() => Task.FromCanceled<string?>(new CancellationToken(canceled: true)));
        Assert.Null(cancelled.Failure);

        var answered = await Workspace.SteerAnswer(() => Task.FromResult<string?>("Understood."));
        Assert.Equal("Understood.", answered.Answer);
        Assert.Contains("could not answer", Workspace.SteerAnswerFailedText);
    }
}
