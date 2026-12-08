using System.Diagnostics;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Review item 4: a background save must not serialize the whole session on the thread that asked for it. Twenty-five engine call sites
/// save, and each one used to pay for the full JSON of a long session before the save even reached the queue.
/// </summary>
public sealed class BackgroundSaveCostTests
{
    [Fact]
    public async Task A_background_save_hands_the_session_over_without_serializing_it_on_the_calling_thread()
    {
        using var box = new Sandbox("save-cost");
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var session = new Session { Request = "Read the fixture and report what it says." };
        for (var index = 0; index < 2000; index++)
            session.Events.Add(new RuntimeEvent { Kind = RuntimeEventKind.Status, Title = "Step " + index, Detail = new string('x', 2000) });

        // What one full save of this session costs, snapshot included, on this thread.
        var started = Stopwatch.GetTimestamp();
        store.Save(session);
        var full = Stopwatch.GetElapsedTime(started);

        var handOver = Stopwatch.GetTimestamp();
        for (var index = 0; index < 20; index++) store.SaveInBackground(session);
        var each = Stopwatch.GetElapsedTime(handOver) / 20;
        await store.FlushAsync().WaitAsync(TimeSpan.FromSeconds(60));

        // Handing the save over must cost a fraction of the snapshot it used to take on this thread (measured: 0.01ms against
        // 8.9ms for the same session before the snapshot moved to the writer thread).
        Assert.True(each * 50 < full, $"handing a save over cost {each.TotalMilliseconds:0.00}ms against a full save of {full.TotalMilliseconds:0.00}ms");
        // The state still reaches disk.
        Assert.NotNull(store.Load(session.Id));
    }
}
