using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>The Memory activity tab copies the session's memory uses under the session lock, which the engine holds while it appends.</summary>
public sealed class ActivityTabLockTests
{
    [AvaloniaFact]
    public void The_memory_tab_waits_for_the_session_lock()
    {
        var session = new Session { Title = "Placeholder run" };
        var memory = typeof(RuntimeActivityView).GetMethod("Memory", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var held = new ManualResetEventSlim();
        var writer = new Thread(() => { lock (session) { held.Set(); Thread.Sleep(400); } });
        writer.Start();
        held.Wait();
        var timer = Stopwatch.StartNew();
        var view = (Control)memory.Invoke(null, [session, Array.Empty<RuntimeEvent>()])!;
        timer.Stop();
        writer.Join();
        Assert.NotNull(view);
        Assert.True(timer.ElapsedMilliseconds >= 250, $"The tab read the list without the session lock ({timer.ElapsedMilliseconds} ms).");
    }
}
