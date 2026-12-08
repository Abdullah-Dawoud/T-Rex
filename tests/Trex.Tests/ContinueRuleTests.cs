using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Continuing unfinished work is offered only when it is safe and would do something. The rule lives in the engine so the desktop buttons
/// and the terminal's next steps read the same answer; a second copy of it is how the two sides drift apart.
/// </summary>
public sealed class ContinueRuleTests
{
    private static Session Interrupted(params TaskItem[] tasks) => new() { Request = "build it", Status = SessionStatus.Interrupted, Mode = "build", Tasks = [.. tasks] };

    [Fact]
    public void An_interrupted_build_with_work_that_never_started_can_continue()
    {
        Assert.True(RequestEngine.CanContinue(Interrupted(new TaskItem { Id = "t1", State = TaskState.Cancelled, QueuedAtInterruption = true })));
    }

    [Fact]
    public void An_interrupted_build_that_finished_every_task_can_continue()
    {
        Assert.True(RequestEngine.CanContinue(Interrupted(new TaskItem { Id = "t1", State = TaskState.Done })));
    }

    [Fact]
    public void A_session_that_is_still_running_cannot_continue()
    {
        var session = Interrupted(new TaskItem { Id = "t1", State = TaskState.Done });
        session.Status = SessionStatus.Running;
        Assert.False(RequestEngine.CanContinue(session));
    }

    [Fact]
    public void A_stop_nobody_confirmed_cannot_continue()
    {
        var session = Interrupted(new TaskItem { Id = "t1", State = TaskState.Done });
        session.Status = SessionStatus.Stopping;
        Assert.False(RequestEngine.CanContinue(session));
    }

    [Fact]
    public void An_interrupted_build_with_no_tasks_cannot_continue()
    {
        Assert.False(RequestEngine.CanContinue(Interrupted()));
    }

    [Fact]
    public void An_interrupted_chat_with_a_task_cannot_continue()
    {
        var session = Interrupted(new TaskItem { Id = "t1", State = TaskState.Done });
        session.Mode = "ask";
        Assert.False(RequestEngine.CanContinue(session));
    }
}
