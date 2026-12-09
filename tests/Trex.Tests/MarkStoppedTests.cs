using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A session left running by an app that was killed was still running after the restart, with its approval unanswered. The startup pass
/// walks the index; this is the same mark, callable from the screen that opens the chat.
/// </summary>
public sealed class MarkStoppedTests
{
    [Fact]
    public void A_session_nothing_runs_is_marked_interrupted_with_its_approval_expired()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-markstopped-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = new Session { Status = SessionStatus.Running, Mode = "build", Request = "Read the notes folder" };
        session.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, State = "Waiting", NativeId = "approval-1", Title = "Allow reading a folder outside the project?" });
        Assert.True(store.Save(session));

        Assert.True(store.MarkStopped(session));

        var saved = store.Load(session.Id);
        Assert.NotNull(saved);
        Assert.Equal(SessionStatus.Interrupted, saved!.Status);
        // Resolving an approval appends the resolution, so the open request and its expiry are both on the record.
        Assert.Contains(saved.Events, item => item.Kind == RuntimeEventKind.ApprovalUsed && item.State == "Expired" && item.NativeId == "approval-1");
        Assert.Contains(saved.Timeline, item => item.Text.Contains("T-Rex stopped while this request was running", StringComparison.Ordinal));
    }

    [Fact]
    public void An_approval_stored_with_no_state_is_still_closed()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-markstopped-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = new Session { Status = SessionStatus.Running, Mode = "build", Request = "Change the files" };
        // What a killed run leaves behind: a title and no state.
        session.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, State = "", NativeId = "approve1", Title = "Waiting for your approval to change files" });
        Assert.True(store.Save(session));

        Assert.True(store.MarkStopped(session));

        var saved = store.Load(session.Id);
        Assert.Contains(saved!.Events, item => item.Kind == RuntimeEventKind.ApprovalUsed && item.State == "Expired" && item.NativeId == "approve1");
    }

    [Fact]
    public void A_finished_session_is_left_alone()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-markstopped-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new SessionStore(root);
        var session = new Session { Status = SessionStatus.Complete, Mode = "build", Request = "List the files" };
        Assert.True(store.Save(session));

        Assert.False(store.MarkStopped(session));
    }
}
