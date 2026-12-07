using System.Diagnostics;
using System.Text;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 70: waiting for the history index lock has a time limit, and a lock that stays busy fails with a message that names
/// the process holding it instead of a raw IO error after hundreds of retries.
/// </summary>
[Collection("SessionIndexLock")]
public sealed class SessionIndexLockTests
{
    [Fact]
    public void A_busy_index_fails_with_the_holder_named()
    {
        using var box = new Sandbox("session-index-lock");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Assert.True(store.Save(new Session { Id = "s1", Request = "Fixture request", Project = box.Project }));
        var previous = SessionStore.IndexLockTimeout;
        SessionStore.IndexLockTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            // Another holder, shaped like a T-Rex process: it keeps the lock and has written its process id.
            using (var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                held.SetLength(0);
                held.Write(Encoding.ASCII.GetBytes(Environment.ProcessId.ToString()));
                held.Flush();
                var clock = Stopwatch.StartNew();
                var busy = Assert.Throws<SessionIndexBusyException>(() => store.Delete("s1"));
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Waited {clock.Elapsed.TotalMilliseconds} ms.");
                Assert.Contains($"process {Environment.ProcessId}", busy.Message, StringComparison.Ordinal);
                Assert.Contains("Session history is being updated by", busy.Message, StringComparison.Ordinal);
            }
            // Once the other holder is done, the same call succeeds.
            Assert.True(store.Delete("s1"));
            Assert.Empty(store.List());
        }
        finally { SessionStore.IndexLockTimeout = previous; }
    }

    [Fact]
    public async Task A_holder_that_finishes_within_the_wait_is_a_clean_retry()
    {
        using var box = new Sandbox("session-index-retry");
        var root = Path.Combine(box.Root, "sessions");
        var store = new SessionStore(root);
        Directory.CreateDirectory(root);
        var held = new FileStream(Path.Combine(root, "index.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var save = Task.Run(() => store.Save(new Session { Id = "s2", Request = "Fixture request", Project = box.Project }));
        await Task.Delay(200);
        held.Dispose();
        Assert.True(await save);
        Assert.Single(store.List());
    }
}
