using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// An approval that can never be answered must not leave the screen claiming someone is being waited on. A row that says "Waiting for
/// approval" on a session that is already dead is the same class of lie as a grant that was never given.
/// </summary>
public sealed class StaleApprovalEventTests
{
    [Fact]
    public void A_session_that_stopped_stops_claiming_someone_is_being_asked()
    {
        using var sandbox = new Sandbox("stale-approval");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        var session = new Session { Request = "run the tests", Status = SessionStatus.Running, OwnerPid = 999_999, OwnerStarted = DateTimeOffset.UtcNow.AddDays(-1) };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalRequired, NativeType = "host_approval", NativeId = "a1", Title = "Run the tests", State = "Waiting", TaskId = "t1" });
        store.Save(session);

        Assert.Equal([session.Id], store.MarkInterrupted());

        var reloaded = store.Load(session.Id)!;
        // What a row reads is the newest approval event for that request, whatever kind it is.
        var last = RuntimeEvents.Snapshot(reloaded).Last(item => item.NativeType == "host_approval");
        Assert.NotEqual("Waiting", last.State);
        // The row that claimed a wait is retired in place, not left behind with a second row added after it: a list that shows every
        // recorded event must not carry "Waiting for approval" for a session that is already dead.
        var rows = RuntimeEvents.Snapshot(reloaded).Where(item => item.NativeType == "host_approval" && item.NativeId == "a1").ToArray();
        Assert.Single(rows);
        Assert.Equal("Expired", rows[0].State);
        Assert.Equal(RuntimeEventKind.ApprovalUsed, rows[0].Kind);
    }

    [Fact]
    public void An_answered_approval_is_never_recorded_as_still_waiting()
    {
        using var sandbox = new Sandbox("answered-approval");
        var session = new Session { Request = "run the tests", Status = SessionStatus.Running };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.ApprovalRequired, NativeType = "host_approval", NativeId = "a2", Title = "Run the tests", State = "Waiting", TaskId = "t1" });

        RuntimeEvents.Resolve(session, "a2", "Denied", "You denied this request. Nothing ran.", "Run the tests", "t1", "fixture");

        var row = Assert.Single(RuntimeEvents.Snapshot(session).Where(item => item.NativeType == "host_approval" && item.NativeId == "a2"));
        Assert.Equal("Denied", row.State);
        Assert.Equal("Run the tests", row.Title);
        Assert.Equal("t1", row.TaskId);
        Assert.Contains("Nothing ran", row.Detail);
    }

    [Fact]
    public void An_ending_with_no_waiting_row_is_still_recorded()
    {
        using var sandbox = new Sandbox("orphan-approval");
        var session = new Session { Request = "run the tests", Status = SessionStatus.Running };

        RuntimeEvents.Resolve(session, "a3", "Expired", "This approval expired.");

        var row = Assert.Single(RuntimeEvents.Snapshot(session).Where(item => item.NativeType == "host_approval"));
        Assert.Equal("Expired", row.State);
    }
}
