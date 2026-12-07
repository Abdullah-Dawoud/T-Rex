using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 166: the artifact capture loop caught only cancellation, so one bad
/// file ended live previews for the rest of the session without a word.
/// </summary>
public sealed class ArtifactCaptureFailureTests
{
    [Fact]
    public async Task A_bad_artifact_does_not_stop_later_ones()
    {
        var captured = new List<string>();
        var failures = new List<Exception>();
        await WorkspacePanel.CaptureEach(["a.png", "bad.png", "locked.png", "c.png"], item =>
        {
            if (item == "bad.png") throw new InvalidDataException();
            if (item == "locked.png") return Task.FromException<bool>(new UnauthorizedAccessException());
            captured.Add(item);
            return Task.FromResult(true);
        }, failures.Add, CancellationToken.None);

        Assert.Equal(["a.png", "c.png"], captured);
        Assert.Collection(failures, e => Assert.IsType<InvalidDataException>(e), e => Assert.IsType<UnauthorizedAccessException>(e));
    }

    [Fact]
    public async Task A_cancelled_capture_stops_and_is_not_reported()
    {
        using var scope = new CancellationTokenSource();
        var captured = new List<string>();
        var failures = new List<Exception>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspacePanel.CaptureEach(["a", "b", "c"], item =>
        {
            captured.Add(item);
            if (item == "b") { scope.Cancel(); scope.Token.ThrowIfCancellationRequested(); }
            return Task.FromResult(true);
        }, failures.Add, scope.Token));

        Assert.Equal(["a", "b"], captured);
        Assert.Empty(failures);
    }

    [Fact]
    public async Task A_step_that_says_stop_ends_the_pass()
    {
        var captured = new List<string>();
        await WorkspacePanel.CaptureEach(["a", "b", "c"], item => { captured.Add(item); return Task.FromResult(item != "b"); }, _ => { }, CancellationToken.None);
        Assert.Equal(["a", "b"], captured);
    }

    [Fact]
    public async Task A_timeout_inside_one_capture_is_a_failure_not_a_stop()
    {
        var captured = new List<string>();
        var failures = new List<Exception>();
        await WorkspacePanel.CaptureEach(["slow", "next"], item =>
        {
            if (item == "slow") throw new TaskCanceledException();
            captured.Add(item);
            return Task.FromResult(true);
        }, failures.Add, CancellationToken.None);
        Assert.Equal(["next"], captured);
        Assert.Single(failures);
    }
}
