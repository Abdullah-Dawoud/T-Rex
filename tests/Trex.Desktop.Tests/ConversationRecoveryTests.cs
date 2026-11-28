using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>An old uncertain write must not lock a conversation. Only an exact replay stays saved.</summary>
public sealed class ConversationRecoveryTests
{
    [Theory]
    [InlineData("retry")]
    [InlineData("Try again.")]
    [InlineData("please redo")]
    [InlineData("continue from where it stopped")]
    public void Replay_requests_are_recognised_and_never_count_as_fresh_work(string request)
    {
        Assert.True(Workspace.IsReplayRequest(request));
        Assert.False(Workspace.IsFreshWriteRequest(request, ChatMode.Auto, null));
        Assert.True(Workspace.RecoveryWriteRequested(request, ChatMode.Auto, null));
    }

    [Theory]
    [InlineData("build a Blender scene of the compound from the four images")]
    [InlineData("implement the login form")]
    [InlineData("fix the start button")]
    public void New_write_requests_after_a_failure_are_fresh_work(string request)
    {
        Assert.False(Workspace.IsReplayRequest(request));
        Assert.True(Workspace.IsFreshWriteRequest(request, ChatMode.Auto, null));
    }

    [Theory]
    [InlineData("inspect what changed")]
    [InlineData("explain what happened")]
    [InlineData("review the files")]
    public void Discussion_stays_read_only_recovery(string request) =>
        Assert.False(Workspace.IsFreshWriteRequest(request, ChatMode.Auto, null));

    [Fact]
    public void Ask_mode_is_never_fresh_write() =>
        Assert.False(Workspace.IsFreshWriteRequest("implement the login form", ChatMode.Ask, null));

    [Fact]
    public void Uncertain_write_note_carries_evidence_without_authorising_replay()
    {
        var note = Workspace.UncertainWriteNote([new RecoveryCheckpoint { FailedAgent = "Antigravity", FileObservations = ["src/a.cs: changed"] }]);
        Assert.Contains("Antigravity", note);
        Assert.Contains("src/a.cs", note);
        Assert.Contains("Do not replay", note);
    }
}
