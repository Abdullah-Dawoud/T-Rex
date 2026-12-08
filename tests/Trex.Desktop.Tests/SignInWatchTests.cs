using Trex.Core.Agents;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Spec item 2: the sign-in poll waited five minutes with no cancellation and reported a sign-in it never saw.
/// </summary>
public sealed class SignInWatchTests
{
    [Fact]
    public async Task Running_out_of_attempts_is_not_reported_as_a_sign_in()
    {
        var auth = await Workspace.WaitForSignInAsync(_ => Task.FromResult(AuthCheck.Unknown), TimeSpan.FromMilliseconds(1), 3, CancellationToken.None);

        Assert.Null(auth);
    }

    [Fact]
    public async Task A_detected_sign_in_returns_the_check()
    {
        var calls = 0;
        var auth = await Workspace.WaitForSignInAsync(_ => Task.FromResult(++calls < 2 ? AuthCheck.Unknown : new AuthCheck(AuthState.SignedIn, "ready")),
            TimeSpan.FromMilliseconds(1), 5, CancellationToken.None);

        Assert.NotNull(auth);
        Assert.Equal(AuthState.SignedIn, auth!.State);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Cancelling_stops_the_wait_at_once()
    {
        using var cancel = new CancellationTokenSource();
        var task = Workspace.WaitForSignInAsync(_ => Task.FromResult(AuthCheck.Unknown), TimeSpan.FromSeconds(30), 60, cancel.Token);
        cancel.Cancel();

        var auth = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(auth);
    }

    [Fact]
    public async Task A_check_that_throws_is_retried_instead_of_ending_the_wait()
    {
        var calls = 0;
        var auth = await Workspace.WaitForSignInAsync(_ => ++calls < 2
                ? throw new InvalidOperationException("the agent is busy")
                : Task.FromResult(new AuthCheck(AuthState.SignedIn)),
            TimeSpan.FromMilliseconds(1), 5, CancellationToken.None);

        Assert.Equal(AuthState.SignedIn, auth!.State);
    }
}
