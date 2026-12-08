using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>"Delete all sessions" keeps running sessions, as the retention setting promises, and reports how many it kept.</summary>
public sealed class DeleteAllSessionsTests
{
    [Fact]
    public void Delete_all_keeps_running_sessions_and_counts_them()
    {
        using var sandbox = new Sandbox("delete-all");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        var finished = new Session { Title = "Finished", Status = SessionStatus.Complete };
        var running = new Session { Title = "Running", Status = SessionStatus.Running, OwnerPid = Environment.ProcessId };
        var parked = new Session { Title = "Parked in the background", Status = SessionStatus.Complete };
        foreach (var session in new[] { finished, running, parked }) Assert.True(store.Save(session));

        var (deleted, skipped) = store.DeleteAllExceptRunning([parked.Id]);

        Assert.Equal(1, deleted);
        Assert.Equal(2, skipped);
        Assert.Equal(new[] { parked.Id, running.Id }.Order(), store.List().Select(item => item.Id).Order());
    }
}
