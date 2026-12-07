using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>The one-second clock updates the elapsed time only. The plan list is rebuilt only when what it shows changes.</summary>
public sealed class HomeClockRefreshTests
{
    private static StackPanel List(LivePlanBar bar) =>
        (StackPanel)typeof(LivePlanBar).GetField("_list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bar)!;

    [AvaloniaFact]
    public void A_clock_tick_on_a_running_session_does_not_rebuild_the_plan_list()
    {
        var session = new Session { Title = "Synthetic run", Status = SessionStatus.Running };
        session.Tasks.Add(new TaskItem { Id = "t1", Title = "One", State = TaskState.Done });
        session.Tasks.Add(new TaskItem { Id = "t2", Title = "Two", State = TaskState.Running, Started = DateTimeOffset.UtcNow.AddSeconds(-5) });
        var bar = new LivePlanBar(id => id);
        // Work order item 156: the list is built only while the curtain is open, so open it first.
        bar.Toggle();

        bar.Refresh(session, running: true);
        var rows = List(bar).Children.ToList();
        Assert.Equal(2, rows.Count);

        bar.Refresh(session, running: true);
        Assert.Equal(rows, List(bar).Children.ToList());

        session.Tasks[1].State = TaskState.Done;
        bar.Refresh(session, running: true);
        Assert.NotSame(rows[1], List(bar).Children[1]);
    }
}
