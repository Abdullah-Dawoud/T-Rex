using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Continuation health: a recovery checkpoint must guard only work that is still unfinished. A checkpoint left behind by a task that has since
/// finished used to hold the whole session read-only, which left the remaining tasks with no way to continue at all.
/// </summary>
public sealed class ContinuationHealthTests
{
    [Fact]
    public void A_checkpoint_for_a_finished_task_does_not_block_resuming_the_rest_of_the_plan()
    {
        var session = new Session { Id = "continuation-finished", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Queued, AffectedFiles = ["b.txt"] });
        session.RecoveryCheckpoints.Add(new()
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required",
        });

        // The checkpoint was made for t1, which has since finished: what it was unsure about is the verified result now.
        Assert.False(RequestEngine.HoldsWrites(session, session.RecoveryCheckpoints[0]));
        Assert.Equal("t2", Assert.Single(RequestEngine.ResumableTasks(session)).Id);
        Assert.True(RequestEngine.CanResumePlan(session));
    }

    [Fact]
    public void A_checkpoint_for_unfinished_work_still_blocks_the_resume()
    {
        var session = new Session { Id = "continuation-unfinished", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Failed, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write a.txt again", State = TaskState.Queued, AffectedFiles = ["a.txt"] });
        session.RecoveryCheckpoints.Add(new() { TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true });

        Assert.True(RequestEngine.HoldsWrites(session, session.RecoveryCheckpoints[0]));
        // t2 writes a file the interrupted write may have touched, so it waits for the inspection.
        Assert.Empty(RequestEngine.ResumableTasks(session));
        Assert.False(RequestEngine.CanResumePlan(session));
    }

    [Fact]
    public void A_finished_task_resolves_only_its_own_checkpoint()
    {
        var session = new Session { Id = "continuation-resolve", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Failed });
        var resolved = new RecoveryCheckpoint
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required",
            NextAction = "Inspect the files before retrying.",
        };
        var outstanding = new RecoveryCheckpoint { TaskId = "t2", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required" };
        session.RecoveryCheckpoints.AddRange([resolved, outstanding]);

        RequestEngine.ResolveCheckpoints(session, "t1");

        Assert.False(resolved.WriteInspectionRequired);
        Assert.Equal("Resolved: the task finished", resolved.State);
        Assert.Equal("", resolved.NextAction);
        // The unfinished task keeps its inspection: nothing about it was verified.
        Assert.True(outstanding.WriteInspectionRequired);
        Assert.True(outstanding.BlocksWrites);
    }

    [Fact]
    public void A_crash_checkpoint_for_a_task_that_later_finished_no_longer_holds_the_session_read_only()
    {
        // What SessionStore.MarkInterrupted writes when the app stops mid-write, and the task is then finished by a repair or a continuation.
        var session = new Session { Id = "continuation-crash", Status = SessionStatus.Failed, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Blocked, BlockKind = "dependency", AffectedFiles = ["b.txt"] });
        session.RecoveryCheckpoints.Add(new()
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: interrupted write",
            Reason = "T-Rex stopped before the task reported completion.",
        });

        Assert.True(RequestEngine.CanResumePlan(session));
        Assert.Equal("t2", Assert.Single(RequestEngine.ResumableTasks(session)).Id);
    }
}
