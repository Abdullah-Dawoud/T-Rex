using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Session state at exit. <c>SessionStore.FlushAsync</c> had no caller anywhere in <c>src</c>, so a quit during a run dropped the last
/// turns, the checkpoint and the final status even on a clean exit, and the flush itself returned only the current writer task, so a save
/// queued while it ran was not covered. Closing now lets the run reach a terminal state and write its own last session, then waits for the
/// queue, and only then saves workspace state.
/// </summary>
public sealed class SessionShutdownPersistenceTests
{
    [Fact]
    public async Task A_clean_exit_writes_every_queued_session_save()
    {
        using var box = new Sandbox("session-exit-flush");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Directory.CreateDirectory(root);
        // The index is busy, so both saves are still queued when the app starts closing.
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        store.SaveInBackground(session);
        lock (session) session.Title = "last queued before quit";
        store.SaveInBackground(session);
        var release = Task.Run(async () => { await Task.Delay(150); held.Dispose(); });

        // No run is left to wait for: this is the queue alone, which is what a clean exit must not drop.
        Assert.True(SessionShutdown.WaitForWrites(store, [], TimeSpan.FromSeconds(20)));
        await release;

        Assert.Equal("last queued before quit", store.Load("s1")!.Title);
        Assert.Equal(0, store.UnflushedSessions);
    }

    [Fact]
    public async Task A_flush_covers_a_save_queued_from_another_thread_while_it_runs()
    {
        using var box = new Sandbox("session-flush-race");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Directory.CreateDirectory(root);
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        store.SaveInBackground(session);
        var flush = store.FlushAsync();
        await Task.Delay(100);
        // Still flushing: the writer is waiting for the index.
        Assert.False(flush.IsCompleted);
        var other = Task.Run(() =>
        {
            lock (session) session.Title = "queued during the flush";
            store.SaveInBackground(session);
        });
        await other;
        held.Dispose();

        await flush.WaitAsync(TimeSpan.FromSeconds(20));

        // The flush completed only once the queue was empty, and it covered the save that arrived after it started.
        Assert.Equal("queued during the flush", store.Load("s1")!.Title);
        Assert.Equal(0, store.UnflushedSessions);
    }

    [Fact]
    public async Task Repeated_flushes_never_lose_the_newest_save()
    {
        using var box = new Sandbox("session-flush-loop");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        for (var round = 0; round < 200; round++)
        {
            lock (session) session.Title = "before " + round;
            store.SaveInBackground(session);
            var flush = store.FlushAsync();
            lock (session) session.Title = "during " + round;
            store.SaveInBackground(session);
            await flush;
            // A save that arrived just as the writer found the queue empty may still be writing; the second flush settles it.
            await store.FlushAsync();
            Assert.Equal(0, store.UnflushedSessions);
            Assert.Equal("during " + round, store.Load("s1")!.Title);
        }
    }

    [Fact]
    public async Task Closing_waits_for_the_run_to_write_its_last_session_before_state_is_saved()
    {
        using var box = new Sandbox("session-exit-order");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Assert.True(store.Save(session));
        // A run that reaches a terminal state and writes it itself, as the engine does when the app closes: one queued progress save,
        // then the deliberate final write.
        var run = Task.Run(async () =>
        {
            await Task.Delay(120);
            lock (session) session.Status = SessionStatus.Interrupted;
            store.SaveInBackground(session);
            store.Save(session);
        });

        Assert.True(SessionShutdown.WaitForWrites(store, [run], TimeSpan.FromSeconds(20)));

        // Workspace state is saved after this point, so the terminal status and every turn must already be on disk.
        Assert.Equal(SessionStatus.Interrupted, store.Load("s1")!.Status);
        Assert.Equal(0, store.UnflushedSessions);
    }

    [Fact]
    public void A_run_that_outlasts_the_closing_budget_is_reported_instead_of_hidden()
    {
        using var box = new Sandbox("session-exit-timeout");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var stuck = new TaskCompletionSource();
        Assert.False(SessionShutdown.WaitForWrites(store, [stuck.Task], TimeSpan.FromMilliseconds(150)));
    }
}
