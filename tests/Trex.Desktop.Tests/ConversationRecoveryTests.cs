using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>A failure never locks a conversation. "continue" and its forms resume the unfinished saved tasks.</summary>
public sealed class ConversationRecoveryTests
{
    [Theory]
    [InlineData("continue")]
    [InlineData("Continue.")]
    [InlineData("go on")]
    [InlineData("keep going")]
    [InlineData("carry on")]
    [InlineData("proceed")]
    [InlineData("retry")]
    [InlineData("Try again.")]
    [InlineData("resume")]
    [InlineData("please redo")]
    [InlineData("ok continue")]
    [InlineData("continue please")]
    [InlineData("continue from where it stopped")]
    [InlineData("كمل")]
    [InlineData("كمّل")]
    [InlineData("استمر")]
    [InlineData("تابع")]
    [InlineData("واصل")]
    [InlineData("أكمل")]
    [InlineData("كمل الشغل")]
    [InlineData("أعد المحاولة")]
    [InlineData("يلا كمل")]
    public void Resume_words_are_recognised(string request) => Assert.True(Workspace.IsReplayRequest(request));

    [Theory]
    [InlineData("build a Blender scene of the compound from the four images")]
    [InlineData("implement the login form")]
    [InlineData("continue the story with a 3D chapter")]
    [InlineData("what does continue mean")]
    public void Other_messages_are_not_a_resume(string request) => Assert.False(Workspace.IsReplayRequest(request));

    [Fact]
    public void Uncertain_write_note_carries_evidence_without_authorising_replay()
    {
        var note = Workspace.UncertainWriteNote([new RecoveryCheckpoint { FailedAgent = "Antigravity", FileObservations = ["src/a.cs: changed"] }]);
        Assert.Contains("Antigravity", note);
        Assert.Contains("src/a.cs", note);
        Assert.Contains("Do not replay", note);
    }

    [Fact]
    public void An_old_uncertain_write_never_blocks_and_a_failed_build_can_resume_its_unfinished_tasks()
    {
        var session = new Session
        {
            Mode = "build", Status = SessionStatus.Failed, Request = "make the site",
            Tasks =
            [
                new TaskItem { Id = "t1", State = TaskState.Done, Result = "done" },
                new TaskItem { Id = "t2", State = TaskState.Failed, Attempts = 1, AffectedFiles = ["index.html"] },
                new TaskItem { Id = "t3", State = TaskState.Blocked, BlockKind = "dependency", Dependencies = ["t2"] },
            ],
            RecoveryCheckpoints = [new RecoveryCheckpoint { TaskId = "t2", WriteInspectionRequired = true, Reason = "OpenCode stopped" }],
        };
        Assert.False(RequestEngine.RequiresWriteInspection(session));
        Assert.All(session.RecoveryCheckpoints, checkpoint => Assert.False(checkpoint.BlocksWrites));
        Assert.True(RequestEngine.CanResumeUnfinished(session));
        Assert.Equal(2, RequestEngine.PrepareResume(session));
        Assert.Equal(SessionStatus.Interrupted, session.Status);
        Assert.Equal(TaskState.Done, session.Tasks[0].State);
        Assert.True(session.Tasks[1].QueuedAtInterruption);
        Assert.True(session.Tasks[2].QueuedAtInterruption);
        Assert.False(session.Tasks[0].QueuedAtInterruption);
    }
}
