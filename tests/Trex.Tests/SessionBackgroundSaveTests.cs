using System.Diagnostics;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 69: a progress save does not wait for disk or hold the session lock while writing, queued saves keep only
/// the newest copy, and the index is rewritten only when the session's index entry changes.
/// </summary>
public sealed class SessionBackgroundSaveTests
{
    [Fact]
    public async Task A_background_save_returns_while_the_index_is_locked_and_lands_once_it_is_free()
    {
        using var box = new Sandbox("session-background-save");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s1", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Directory.CreateDirectory(root);
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var clock = Stopwatch.StartNew();
        store.SaveInBackground(session);
        lock (session) session.Status = SessionStatus.Complete;
        store.SaveInBackground(session);
        var waited = clock.Elapsed;
        // The session lock is free while the writer waits for the index lock.
        Assert.True(Monitor.TryEnter(session, TimeSpan.FromMilliseconds(200)));
        Monitor.Exit(session);
        Assert.True(waited < TimeSpan.FromMilliseconds(500), $"Background save blocked the caller for {waited.TotalMilliseconds} ms.");

        await Task.Delay(150);
        held.Dispose();
        await store.FlushAsync();

        Assert.Equal(SessionStatus.Complete, store.Load("s1")!.Status);
        Assert.Equal(SessionStatus.Complete, Assert.Single(store.List()).Status);
    }

    [Fact]
    public async Task A_save_queued_while_the_writer_finishes_is_still_written()
    {
        using var box = new Sandbox("session-save-wakeup");
        var store = new SessionStore(Path.Combine(box.Root, "sessions"));
        var session = new Session { Id = "s4", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        // Each round queues a save, lets the writer reach the end of its queue, and queues the next save around that moment.
        for (var round = 0; round < 200; round++)
        {
            lock (session) session.Title = "round " + round;
            store.SaveInBackground(session);
            Thread.SpinWait(round * 50);
            lock (session) session.Title = "final " + round;
            store.SaveInBackground(session);
            await store.FlushAsync();
            Assert.Equal("final " + round, store.Load("s4")!.Title);
        }
    }

    [Fact]
    public void The_index_is_rewritten_only_when_the_entry_changes()
    {
        using var box = new Sandbox("session-index-skip");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s2", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Assert.True(store.Save(session));
        var index = Path.Combine(root, "index.json");
        var first = File.GetLastWriteTimeUtc(index);
        File.SetLastWriteTimeUtc(index, first.AddMinutes(-5));
        var marked = File.GetLastWriteTimeUtc(index);

        Assert.True(store.Save(session));
        Assert.Equal(marked, File.GetLastWriteTimeUtc(index));

        lock (session) session.Status = SessionStatus.Complete;
        Assert.True(store.Save(session));
        Assert.NotEqual(marked, File.GetLastWriteTimeUtc(index));
        Assert.Equal(SessionStatus.Complete, Assert.Single(store.List()).Status);
    }

    [Fact]
    public async Task An_older_queued_copy_never_replaces_a_newer_saved_one()
    {
        using var box = new Sandbox("session-save-order");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        var session = new Session { Id = "s3", Request = "Fixture request", Project = box.Project, Status = SessionStatus.Running };
        Directory.CreateDirectory(root);
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        store.SaveInBackground(session);
        lock (session) session.Status = SessionStatus.Complete;
        var final = Task.Run(() => store.Save(session));
        await Task.Delay(150);
        held.Dispose();
        Assert.True(await final);
        await store.FlushAsync();
        Assert.Equal(SessionStatus.Complete, store.Load("s3")!.Status);
    }
}
