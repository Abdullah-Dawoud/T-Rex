using System.Diagnostics;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Serializing the whole session was paid on the caller's thread by every save: <c>SaveInBackground</c> coalesced the disk write but built
/// the JSON document before queueing it, so the thread driving the agents paid for the whole session at every task, status and artifact
/// transition, and that cost grows with the run. The document is now built by the writer, and only the newest queued state is built at all.
/// </summary>
public sealed class SessionWriteOffThreadTests
{
    [Fact]
    public async Task A_background_save_returns_without_waiting_for_the_session()
    {
        using var box = new Sandbox("session-save-off-thread");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Assert.True(store.Save(session));

        // Another thread holds the session: building the document needs that lock, queueing the save does not.
        using var gate = new ManualResetEventSlim();
        var holder = Task.Run(() => { lock (session) gate.Wait(TimeSpan.FromSeconds(30)); });
        var waiting = Stopwatch.StartNew();
        while (Monitor.TryEnter(session)) { Monitor.Exit(session); if (waiting.Elapsed > TimeSpan.FromSeconds(10)) break; }
        var clock = Stopwatch.StartNew();
        store.SaveInBackground(session);
        var queued = clock.Elapsed;
        await Task.Delay(200);
        gate.Set();
        await holder;
        await store.FlushAsync();

        Assert.True(queued < TimeSpan.FromMilliseconds(250), $"SaveInBackground blocked the caller for {queued.TotalMilliseconds:0} ms while the session lock was held.");
        Assert.Equal(0, store.UnflushedSessions);
    }

    [Fact]
    public async Task Only_the_newest_queued_state_of_a_session_is_written()
    {
        using var box = new Sandbox("session-save-coalesce");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Directory.CreateDirectory(root);
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        for (var step = 0; step < 5; step++)
        {
            lock (session) session.Title = "step " + step;
            store.SaveInBackground(session);
        }
        held.Dispose();
        await store.FlushAsync();

        Assert.Equal("step 4", store.Load("s1")!.Title);
        Assert.Equal(0, store.UnflushedSessions);
    }
}
