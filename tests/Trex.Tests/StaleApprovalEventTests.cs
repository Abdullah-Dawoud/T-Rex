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
    }
}
