using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 98: the checkpoint list was capped at 50 by dropping the oldest, so an older checkpoint that required write
/// inspection could be dropped and resume was offered again before anyone inspected the files.
/// </summary>
public sealed class CheckpointEvictionTests
{
    private static Session Interrupted()
    {
        var session = new Session { Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "write", State = TaskState.Failed, AffectedFiles = ["src/app.cs"], Attempts = 1 });
        session.Tasks.Add(new() { Id = "next", State = TaskState.Queued, AffectedFiles = ["docs/notes.md"] });
        return session;
    }

    [Fact]
    public void A_blocking_checkpoint_survives_more_than_fifty_checkpoints_and_resume_stays_refused()
    {
        var session = Interrupted();
        session.RecoveryCheckpoints.Add(new() { TaskId = "write", WriteInspectionRequired = true, Reason = "Provider failed during writes" });
        for (var index = 0; index < 60; index++)
        {
            session.RecoveryCheckpoints.Add(new() { TaskId = "next", Reason = "HTTP 429 " + index });
            RequestEngine.TrimCheckpoints(session.RecoveryCheckpoints);
        }

        Assert.Equal(RequestEngine.MaximumCheckpoints, session.RecoveryCheckpoints.Count);
        Assert.Contains(session.RecoveryCheckpoints, item => item.BlocksWrites);
        Assert.False(RequestEngine.CanResumePlan(session));
    }

    [Fact]
    public void A_task_that_writes_a_file_an_uninspected_write_touched_is_not_resumable()
    {
        var session = Interrupted();
        session.Tasks.Add(new() { Id = "overlap", State = TaskState.Queued, AffectedFiles = ["src\\app.cs"] });
        session.RecoveryCheckpoints.Add(new() { TaskId = "write", WriteInspectionRequired = true, Reason = "Provider failed during writes" });

        var resumable = RequestEngine.ResumableTasks(session).Select(task => task.Id).ToList();

        Assert.Contains("next", resumable);
        Assert.DoesNotContain("overlap", resumable);
    }
}
