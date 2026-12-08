using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order items 180 and 181: many threads saving at once, and the trim that keeps a session file from growing without a bound.
/// The trim was only ever asserted on the in-memory list, so nothing showed that what a trimmed session writes is what a later read gets
/// back, and the save path itself had no test under contention.
/// </summary>
public sealed class SessionPersistenceRaceTests
{
    private static SessionStore Store(Sandbox box) => new(Path.Combine(box.Root, "sessions"));

    [Fact]
    public async Task Concurrent_saves_leave_every_session_readable_and_keep_the_last_write()
    {
        using var box = new Sandbox("save-race");
        var store = Store(box);
        const int writers = 8;
        const int each = 15;
        var failures = new List<string>();
        var tasks = new List<Task>();
        for (var writer = 0; writer < writers; writer++)
        {
            var index = writer;
            tasks.Add(Task.Run(() =>
            {
                for (var round = 0; round < each; round++)
                {
                    // Distinct sessions from every thread, plus one session id that all of them rewrite at the same time.
                    if (!store.Save(new Session { Id = $"w{index}-{round}", Request = $"w{index}-{round}", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }))
                        lock (failures) failures.Add($"w{index}-{round}");
                    if (!store.Save(new Session { Id = "shared", Request = $"shared {index} {round}", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }))
                        lock (failures) failures.Add("shared");
                }
            }));
        }
        await Task.WhenAll(tasks);

        Assert.Empty(failures);
        // A torn write would come back as null or as a session that does not parse.
        for (var writer = 0; writer < writers; writer++)
            for (var round = 0; round < each; round++)
                Assert.Equal($"w{writer}-{round}", store.Load($"w{writer}-{round}")?.Request);
        Assert.Equal(writers * each + 1, store.List().Count);
        Assert.Equal(0, store.UnflushedSessions);
        Assert.NotNull(store.Load("shared"));

        // The last write still wins after the race: nothing was left queued to overwrite it later.
        Assert.True(store.Save(new Session { Id = "shared", Request = "after the race", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow }));
        Assert.Equal("after the race", store.Load("shared")!.Request);
    }

    [Fact]
    public void A_trimmed_session_writes_and_reads_back_trimmed()
    {
        using var box = new Sandbox("trim");
        var store = Store(box);
        var session = new Session { Id = "trim", Request = "many checkpoints", Project = box.Project, CreatedAt = DateTimeOffset.UtcNow };
        session.RecoveryCheckpoints.Add(new() { TaskId = "write", WriteInspectionRequired = true, Reason = "Provider failed during writes" });
        for (var index = 0; index <= RequestEngine.MaximumCheckpoints + 10; index++)
            session.RecoveryCheckpoints.Add(new() { TaskId = "next", Reason = "HTTP 429 " + index });

        RequestEngine.TrimCheckpoints(session.RecoveryCheckpoints);
        Assert.True(store.Save(session));

        var saved = store.Load("trim")!;
        Assert.Equal(RequestEngine.MaximumCheckpoints, saved.RecoveryCheckpoints.Count);
        Assert.Contains(saved.RecoveryCheckpoints, item => item.BlocksWrites);
        Assert.Contains(saved.RecoveryCheckpoints, item => item.Reason == "HTTP 429 " + (RequestEngine.MaximumCheckpoints + 10));
        Assert.DoesNotContain(saved.RecoveryCheckpoints, item => item.Reason == "HTTP 429 0");
    }

    [Fact]
    public void Retention_removes_the_oldest_sessions_from_disk_and_keeps_the_rest_readable()
    {
        using var box = new Sandbox("retention-trim");
        var store = Store(box);
        for (var index = 0; index < 5; index++)
            // A finished session: retention never removes one that is still running.
            Assert.True(store.Save(new Session { Id = $"kept-or-not-{index}", Request = "request " + index, Project = box.Project, Status = SessionStatus.Complete }));

        var before = store.List().Select(item => item.Id).ToList();
        Assert.Equal(3, store.CountExpired(retentionDays: 3650, maxSessions: 2));

        var removed = store.ApplyRetention(retentionDays: 3650, maxSessions: 2);

        Assert.Equal(3, removed);
        var left = store.List().Select(item => item.Id).ToList();
        Assert.Equal(2, left.Count);
        // Whatever the tie-break, the survivors are readable and the removed ones are gone from disk, not just from the index.
        Assert.All(left, id => Assert.NotNull(store.Load(id)));
        Assert.All(before.Except(left), id => Assert.Null(store.Load(id)));
    }
}
