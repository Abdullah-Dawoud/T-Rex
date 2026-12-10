using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's r61 frames: a run ended with the plan list open and the list was still open over the finished plan, and a question waiting under
/// an open list had its whole answer row pushed under the composer with only "Scroll down to answer this request" to say so. This drives the page
/// itself: the plan bar the page builds, the one-second clock the app runs, a real press on the bar, and the Allow once button measured against
/// the visible area of the panel.
/// </summary>
public sealed class PlanListUnderCardTests
{
    private sealed class Consent : IWorkspaceUi
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirm, string cancel) => Task.FromResult(true);
        public void Toast(string title, string message, ToastKind kind) { }
        public void Notify(string title, string message, ToastKind kind, bool onlyWhenInactive = false) { }
        public Task<ApprovalDecision> ApprovalAsync(ApprovalRequest request) => Task.FromResult(ApprovalDecision.Deny);
        public Task<MissingChoice> ResolveMissingAsync(MissingCapability missing, IReadOnlyList<MissingCapability> all) => Task.FromResult(MissingChoice.Cancel);
        public Task<bool> ConnectToolAsync(string skillId) => Task.FromResult(false);
    }

    /// <summary>A home page on a real window, with the page's own clock available to drive the plan bar the app drives.</summary>
    private sealed class Screen : IDisposable
    {
        private readonly string _root;
        public readonly TrexCore Core;
        public readonly Workspace Workspace;
        public readonly MainWindow Main;
        public readonly string Project;

        public Screen(double height = 700)
        {
            _root = Path.Combine(Path.GetTempPath(), "trex-plan-list-" + Guid.NewGuid().ToString("N"));
            Project = Path.Combine(_root, "project");
            Directory.CreateDirectory(Project);
            Core = new TrexCore(PlatformFactory.Create(Path.Combine(_root, "home")));
            Core.Settings.FirstRunComplete = true;
            Core.Settings.CheckForUpdates = false;
            Workspace = new Workspace(Core, Project) { Ui = new Consent() };
            Main = new MainWindow(Workspace) { Width = 900, Height = height };
            Main.Show();
            Main.Navigate("home");
            Pump();
        }

        public void Pump() => PlanListUnderCardTests.Pump(Main);

        public LivePlanBar Bar => Main.GetVisualDescendants().OfType<LivePlanBar>().Single();

        /// <summary>
        /// A chat on screen with a plan. ShowSession marks any active status as Interrupted because no engine in this process owns the run,
        /// which is right for a page that opens a saved chat and wrong for a harness that has to present a run in progress, so the status the
        /// caller asked for is put back afterwards. Nothing else re-stamps it: the bar then reads the status the page would read from a real run.
        /// </summary>
        public Session ShowPlan(SessionStatus status, TaskState second)
        {
            var session = new Session
            {
                Id = "plan-" + Guid.NewGuid().ToString("N"),
                Project = Project,
                Status = status,
                Request = "goal",
                Tasks =
                [
                    new() { Id = "t1", Title = "One", State = TaskState.Done },
                    new() { Id = "t2", Title = "Two", State = second, Started = DateTimeOffset.UtcNow },
                    new() { Id = "t3", Title = "Three", State = TaskState.Queued },
                ],
            };
            Workspace.ShowSession(session);
            session.Status = status;
            return session;
        }

        /// <summary>
        /// The one-second clock, which is what feeds the plan bar and what opens the curtain on a new plan. It only runs while a run has an engine,
        /// which a headless window never has, so its body is called directly: everything inside it is the production code.
        /// </summary>
        public void Clock()
        {
            var page = Main.Page<HomePage>("home");
            typeof(HomePage).GetMethod("RefreshClock", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
        }

        /// <summary>
        /// The page's own Refresh: HomePage.cs:127 binds Workspace.SessionChanged to it, and the engine raises SessionChanged from SetStatus
        /// when a run reaches its end. This is the path the app takes at request_end, with no clock tick anywhere in it.
        /// </summary>
        public void Refresh()
        {
            var page = Main.Page<HomePage>("home");
            typeof(HomePage).GetMethod("Refresh", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
            Pump();
        }

        public void Settle(int passes = 6)
        {
            for (var pass = 0; pass < passes; pass++) { Pump(); Clock(); }
        }

        public void Press(Visual target)
        {
            var centre = target.TranslatePoint(new Point(target.Bounds.Width / 2, Math.Min(10, target.Bounds.Height / 2)), Main);
            Assert.NotNull(centre);
            var at = centre!.Value;
            Assert.True(at.Y >= 0 && at.Y <= Main.Bounds.Height && at.X >= 0 && at.X <= Main.Bounds.Width,
                $"the bar is off the window (x={at.X:F0} y={at.Y:F0} window={Main.Bounds.Width:F0}x{Main.Bounds.Height:F0}), so a press cannot land on it");
            Main.MouseMove(at);
            Main.MouseDown(at, MouseButton.Left);
            Main.MouseUp(at, MouseButton.Left);
            Pump();
        }

        public void Dispose()
        {
            Main.Close();
            Workspace.Shutdown();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static ApprovalRequest Request(string title) => new(title, Detail(14), ["OpenCode"])
    {
        Capability = "task-access:write;commands;", Risk = ApprovalRisk.Destructive, Provider = "opencode:default", TaskId = "task-a", ToolId = "task-access",
    };

    private static string Detail(int lines) => string.Join("\n\n", Enumerable.Range(1, lines).Select(line => $"Line {line} of what this request changes in the project."));

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task Cancel(Workspace workspace, params Task<ApprovalDecision>[] pending)
    {
        foreach (var approval in workspace.PendingApprovals.ToArray()) workspace.ResolveApproval(approval.Id, ApprovalScope.Deny);
        await Task.WhenAll(pending);
    }

    [AvaloniaFact]
    public void A_plan_that_outlives_its_run_closes_the_open_list_and_the_next_plan_starts_closed()
    {
        using var screen = new Screen();
        var session = screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Settle();
        var bar = screen.Bar;
        Assert.True(bar.IsVisible, "the plan bar was not on screen, so the case was not reproduced");
        Assert.True(bar.IsExpanded, "the list was not open, so the case the tester hit was not reproduced");

        // The run ends and the plan stays on screen, because a failed run still has a step left to show. Nothing about the plan changed at
        // that moment, only the session's status, so the plan's own key did not move and the bar was never told. The page's Refresh is the
        // method the session's change event is bound to (HomePage.cs:127) and what runs at request_end, and the one-second clock is
        // deliberately not ticked here: that clock is stopped by the same ending.
        session.Status = SessionStatus.Failed;
        screen.Refresh();
        Assert.True(bar.IsVisible, "the finished plan went off screen, so this is not the shape that was reported");
        Assert.False(bar.IsExpanded, "the list stayed open over a run that had ended");

        // The next plan: closed until the person opens it.
        screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Settle();
        Assert.True(screen.Bar.IsVisible);
        Assert.False(screen.Bar.IsExpanded, "the next plan came back with a list open that the person never opened");
    }

    [AvaloniaFact]
    public void Every_open_and_close_of_the_list_writes_one_line_naming_its_reason()
    {
        // The tester had to infer whether the list was open from the time of his own press, because nothing logged it. One line each, with
        // the reason, so a session reads in order: toggled, escape, terminal, card, hidden.
        var lines = new List<string>();
        var bar = new LivePlanBar(id => id) { Log = (name, data) => lines.Add($"{name} {data}") };
        var running = new Session
        {
            Request = "goal", Status = SessionStatus.Running,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
                new() { Id = "t2", Title = "Two", State = TaskState.Queued },
            ],
        };
        bar.Refresh(running, running: true);
        bar.Toggle();
        Assert.Contains(lines, line => line.Contains("plan_list_open") && line.Contains("toggled"));
        bar.Toggle("escape");
        Assert.Contains(lines, line => line.Contains("plan_list_close") && line.Contains("escape"));

        bar.Toggle();
        running.Status = SessionStatus.Complete;
        bar.Refresh(running, running: false);
        Assert.Contains(lines, line => line.Contains("plan_list_close") && line.Contains("terminal"));

        // Every step done and the run over: the bar goes and takes the list with it, whatever the engine's running flag still says.
        foreach (var task in running.Tasks) task.State = TaskState.Done;
        bar.Toggle();
        bar.Refresh(running, running: true);
        Assert.False(bar.IsVisible);
        Assert.False(bar.IsExpanded);
        Assert.Contains(lines, line => line.Contains("plan_list_close") && line.Contains("terminal"));

        bar.Refresh(running, running: false);
        bar.Toggle();
        bar.Close("card");
        Assert.Contains(lines, line => line.Contains("plan_list_close") && line.Contains("card"));

        bar.Toggle();
        bar.Refresh(null, running: false);
        Assert.Contains(lines, line => line.Contains("plan_list_close") && line.Contains("hidden"));
    }

    [AvaloniaFact]
    public async Task One_slow_press_on_the_bar_writes_exactly_one_plan_list_line()
    {
        // The tester's session: one press on the bar, plan_list_close at 18:40:22.429 and plan_list_open at 18:40:22.556, 127 ms apart, with a
        // single window_press naming the bar itself. A press held for about that long and released is the shape, so this holds the button down
        // for 130 ms and counts the lines: one press must produce one line, whichever handler answers it.
        var lines = new List<string>();
        var bar = new LivePlanBar(id => id) { Log = (name, data) => lines.Add($"{name} {data}") };
        bar.Refresh(new Session
        {
            Request = "goal", Status = SessionStatus.Running,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
                new() { Id = "t2", Title = "Two", State = TaskState.Queued },
            ],
        }, running: true);
        var window = new Window { Width = 500, Height = 300, Content = bar };
        try
        {
            window.Show();
            for (var pass = 0; pass < 3; pass++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var at = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window);
            Assert.NotNull(at);
            window.MouseMove(at!.Value);
            for (var pass = 0; pass < 3; pass++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            window.MouseDown(at.Value, MouseButton.Left);
            await Task.Delay(130);
            for (var pass = 0; pass < 3; pass++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            window.MouseUp(at.Value, MouseButton.Left);
            for (var pass = 0; pass < 3; pass++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            var list = string.Join(" | ", lines);
            Assert.True(lines.Count == 1, $"one press wrote {lines.Count} plan_list lines: {list}");
            Assert.Contains("plan_list_open", lines[0]);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_list_the_person_closed_is_not_reopened_by_the_clock()
    {
        // The tester's session: one press closed the list, and 127 ms later the one-second clock's auto-open opened it again, logging the default
        // reason so it looked like a second press. The person's own open settles the curtain, so nothing on a clock tick can re-open what they
        // closed. This presses twice with no further input and then lets the clock run.
        using var screen = new Screen();
        screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Pump();
        var bar = screen.Bar;
        Assert.True(bar.IsVisible, "the plan bar was not on screen, so the case was not reproduced");
        Assert.False(bar.IsExpanded, "the list was already open before the person touched it");

        screen.Press(bar);          // the person opens it
        Assert.True(bar.IsExpanded, "the press did not open the list");
        screen.Press(bar);          // and closes it
        Assert.False(bar.IsExpanded, "the second press did not close the list");

        // No further input. The clock ticks as it does every second while a run is going.
        for (var pass = 0; pass < 4; pass++) { screen.Pump(); screen.Clock(); }
        Assert.False(bar.IsExpanded, "the clock re-opened a list the person had just closed");
    }

    [AvaloniaFact]
    public async Task A_card_that_does_not_fit_brings_its_answer_row_inside_a_panel_the_height_of_a_real_one()
    {
        // The same measurement the tester complained about, at a panel height that resembles his window rather than a 190 px test viewport: the
        // card is taller than the space above the composer, so its answer row is the thing that has to be inside the band the person can see.
        using var screen = new Screen(height: 1100);
        screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Settle();

        var pending = screen.Workspace.RequestApprovalAsync(Request("Allow OpenCode to run #1?"), CancellationToken.None);
        for (var pass = 0; pass < 6; pass++) { screen.Pump(); await Task.Delay(20); }

        var allow = screen.Main.GetVisualDescendants().OfType<Button>()
            .Last(button => AutomationProperties.GetName(button) == "Allow once");
        var scroller = allow.GetVisualAncestors().OfType<ScrollViewer>().Last(view => view.Extent.Height > view.Viewport.Height);
        var card = allow.GetVisualAncestors().OfType<Border>().First(border => border.GetVisualDescendants().Contains(allow));
        // How much of a 1100 px window the panel gets is a platform fact: Windows draws taller chrome and text, and the same window left
        // a 688 px panel there against the 700 px floor below. The window grows until the panel itself reaches the floor, so the test
        // measures a real panel on every platform instead of assuming one platform's metrics. It stops at the floor: the card still has
        // to be taller than the panel, which is the shape the tester was in.
        for (var attempt = 0; attempt < 10 && scroller.Viewport.Height < 700; attempt++)
        {
            screen.Main.Height += 40;
            for (var pass = 0; pass < 3; pass++) { screen.Pump(); await Task.Delay(20); }
        }
        var top = allow.TranslatePoint(new Point(0, 0), scroller);
        var what = $"viewport={scroller.Viewport.Height:F0} extent={scroller.Extent.Height:F0} cardHeight={card.Bounds.Height:F0} "
            + $"offset={scroller.Offset.Y:F0} allowTop={top?.Y:F0} allowHeight={allow.Bounds.Height:F0}";
        Assert.True(scroller.Viewport.Height >= 700, "the panel is not the height of a real one, so this measures a test viewport: " + what);
        Assert.True(card.Bounds.Height > scroller.Viewport.Height, "the card fits, so this is not the shape the tester was in: " + what);
        Assert.NotNull(top);
        Assert.True(top!.Value.Y >= -1 && top.Value.Y + allow.Bounds.Height <= scroller.Viewport.Height + 1,
            "the answer row is not fully inside the panel: " + what);
        await Cancel(screen.Workspace, pending);
    }

    [AvaloniaFact]
    public async Task A_question_arriving_while_the_list_is_open_closes_the_list()
    {
        using var screen = new Screen();
        screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Settle();
        Assert.True(screen.Bar.IsExpanded, "the list was not open, so the case was not reproduced");

        var pending = screen.Workspace.RequestApprovalAsync(Request("Allow OpenCode to run #1?"), CancellationToken.None);
        for (var pass = 0; pass < 6; pass++) { screen.Pump(); await Task.Delay(20); }

        Assert.False(screen.Bar.IsExpanded, "the plan list stayed open when a question arrived and pushed the card's answers towards the composer");
        await Cancel(screen.Workspace, pending);
    }

    [AvaloniaFact]
    public async Task Opening_the_list_while_a_question_waits_leaves_the_answer_row_fully_in_view()
    {
        // A window too short to hold a card like the tester's above the composer: the shape he was in.
        using var screen = new Screen(height: 620);
        screen.ShowPlan(SessionStatus.Running, TaskState.Running);
        screen.Settle();

        var pending = screen.Workspace.RequestApprovalAsync(Request("Allow OpenCode to run #1?"), CancellationToken.None);
        for (var pass = 0; pass < 6; pass++) { screen.Pump(); await Task.Delay(20); }

        var bar = screen.Bar;
        Assert.True(bar.IsVisible, "the plan bar was not on screen, so the case was not reproduced");
        // The person's state before they open the list: a closed list and a card waiting for an answer.
        if (bar.IsExpanded) screen.Press(bar);
        for (var pass = 0; pass < 4; pass++) { screen.Pump(); await Task.Delay(20); }
        Assert.False(bar.IsExpanded, "the list is still open before the press, so the case was not reproduced");

        var allow = screen.Main.GetVisualDescendants().OfType<Button>()
            .Last(button => AutomationProperties.GetName(button) == "Allow once");
        // The panel the person is looking at: the outermost scroller the card sits in, not a scroller inside the card.
        var scroller = allow.GetVisualAncestors().OfType<ScrollViewer>().Last(view => view.Extent.Height > view.Viewport.Height);
        // The person scrolls up to the bar, as anyone does to open it, then opens it with a press.
        scroller.Offset = new Vector(scroller.Offset.X, 0);
        screen.Pump();

        screen.Press(bar);
        for (var pass = 0; pass < 6; pass++) { screen.Pump(); await Task.Delay(20); }
        Assert.True(bar.IsExpanded, "the press on the bar did not open the list");

        var top = allow.TranslatePoint(new Point(0, 0), scroller);
        var panel = scroller.TranslatePoint(new Point(0, 0), screen.Main);
        var what = $"viewport={scroller.Viewport.Height:F0} extent={scroller.Extent.Height:F0} offset={scroller.Offset.Y:F0} "
            + $"panelTop={panel?.Y:F0} panelHeight={scroller.Bounds.Height:F0} "
            + $"allowTop={top?.Y:F0} allowHeight={allow.Bounds.Height:F0} barHeight={bar.Bounds.Height:F0}";
        Assert.NotNull(top);
        Assert.True(top!.Value.Y >= -1 && top.Value.Y + allow.Bounds.Height <= scroller.Viewport.Height + 1,
            "the answer row is not fully in view after the list opened: " + what);
        await Cancel(screen.Workspace, pending);
    }
}
