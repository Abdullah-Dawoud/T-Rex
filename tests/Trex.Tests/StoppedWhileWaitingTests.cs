using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A chat left "running" on disk with nothing running it showed as "Saved work" and a Reply box, with nothing saying what it was
/// waiting for. A stop that was an unanswered approval has to be said in words.
/// </summary>
public sealed class StoppedWhileWaitingTests
{
    private static Session Running() => new() { Status = SessionStatus.Running, Mode = "build", Request = "Read the notes folder" };

    [Fact]
    public void A_chat_that_stopped_on_an_unanswered_approval_says_so()
    {
        var session = Running();
        session.Events.Add(new RuntimeEvent
        {
            Kind = RuntimeEventKind.ApprovalRequired, State = "Waiting", NativeId = "approval-1", Title = "Allow reading a folder outside the project?",
        });

        var (stage, label) = WorkflowPhase.Describe(session, session.Events, live: false);

        Assert.Equal(WorkflowStage.SavedWork, stage);
        Assert.Equal("Stopped waiting for your approval", label);
    }

    [Fact]
    public void A_chat_that_stopped_with_nothing_waiting_still_reads_saved_work()
    {
        var session = Running();

        var (stage, label) = WorkflowPhase.Describe(session, session.Events, live: false);

        Assert.Equal(WorkflowStage.SavedWork, stage);
        Assert.Equal(WorkflowPhase.SavedWork, label);
    }

    [Fact]
    public void A_live_chat_is_not_described_as_stopped()
    {
        var session = Running();
        session.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, State = "Waiting", NativeId = "approval-1", Title = "Allow reading" });

        var (_, label) = WorkflowPhase.Describe(session, session.Events, live: true);

        Assert.NotEqual("Stopped waiting for your approval", label);
    }
}
