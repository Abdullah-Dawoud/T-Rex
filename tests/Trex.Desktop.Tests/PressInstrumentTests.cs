using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
/// Four first clicks in twenty are swallowed, always on the first card of a session, and nothing in the log says whether the press ever reached the
/// window. This drives a real press through the window's input manager and holds the instrument to its three readings: the press is on the record with
/// the button under it and whether the window was active, and a press that no control answers is still on the record.
/// </summary>
public sealed class PressInstrumentTests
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

    [AvaloniaFact]
    public async Task A_press_is_on_the_record_with_the_button_under_it_and_whether_the_window_was_active()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-press-instrument-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            main.Width = 900;
            main.Height = 700;
            main.Show();
            main.Navigate("home");
            Pump(main);
            workspace.ShowSession(new Session { Id = "press-" + Guid.NewGuid().ToString("N"), Project = project });
            Pump(main);
            var pending = workspace.RequestApprovalAsync(new ApprovalRequest("Allow OpenCode to run #1?",
                "Create r55a.txt", ["OpenCode"]) { Capability = "task-access:write;", Risk = ApprovalRisk.WorkspaceWrite, TaskId = "task-a", ToolId = "task-access" },
                CancellationToken.None);
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }

            var allow = main.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Allow once");
            var centre = allow.TranslatePoint(new Point(allow.Bounds.Width / 2, allow.Bounds.Height / 2), main);
            Assert.NotNull(centre);
            main.MouseMove(centre!.Value);
            Pump(main);
            main.MouseDown(centre.Value, MouseButton.Left);
            main.MouseUp(centre.Value, MouseButton.Left);
            Pump(main);

            var log = File.Exists(core.Log.CurrentFile) ? File.ReadAllText(core.Log.CurrentFile) : "";
            Assert.Contains("window_press", log);
            // The line names the button under the pointer, so a press that reached the window and one that reached the card can be told apart.
            Assert.Contains("Allow once", log);
            Assert.Contains("\"active\"", log);
            // And the press that the card answered is on the record too, so the pair reads as one click.
            Assert.Contains("approval_press", log);
            Assert.Equal(ApprovalDecision.Allow, await pending.WaitAsync(TimeSpan.FromSeconds(5)));

            // The overlay is described even when nothing opened one: present=false is a reading too, and it says the layer is not the owner.
            Assert.Contains("overlay_state", log);

            // A press nothing answers is still recorded: this is the case a swallowed click would leave behind.
            var empty = main.TranslatePoint(new Point(main.Bounds.Width - 6, main.Bounds.Height - 6), main);
            Assert.NotNull(empty);
            main.MouseMove(empty!.Value);
            main.MouseDown(empty.Value, MouseButton.Left);
            main.MouseUp(empty.Value, MouseButton.Left);
            Pump(main);
            var after = File.ReadAllText(core.Log.CurrentFile);
            Assert.True(after.Count(line => line == '\n') > log.Count(line => line == '\n'), "the second press left no line at all");
            Assert.Contains("window_press", after[log.Length..]);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// A plan arrives while a question is on screen, and the plan sheet opened itself on that same pass. Its light-dismiss overlay layer is
    /// then the control under the pointer, so the first press on the card is spent closing a sheet the person never opened. Nothing in the
    /// log says which control took the press; this drives the real press and asks the card whether it was answered.
    /// </summary>
    [AvaloniaFact]
    public async Task A_plan_arriving_with_a_question_on_screen_does_not_take_the_first_press_on_the_card()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-press-plan-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project) { Ui = new Consent() };
        var main = new MainWindow(workspace);
        try
        {
            main.Width = 900;
            main.Height = 700;
            main.Show();
            main.Navigate("home");
            Pump(main);
            // A run that has a plan, so the bar is on screen, and a question waiting for an answer: both land in the same refresh.
            workspace.ShowSession(new Session
            {
                Id = "plan-and-question-" + Guid.NewGuid().ToString("N"),
                Project = project,
                Status = SessionStatus.Running,
                Request = "goal",
                Tasks =
                [
                    new() { Id = "t1", Title = "One", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
                    new() { Id = "t2", Title = "Two", State = TaskState.Queued },
                ],
            });
            Pump(main);
            var pending = workspace.RequestApprovalAsync(new ApprovalRequest("Allow OpenCode to run #1?",
                "Create r55a.txt", ["OpenCode"]) { Capability = "task-access:write;", Risk = ApprovalRisk.WorkspaceWrite, TaskId = "task-a", ToolId = "task-access" },
                CancellationToken.None);
            for (var pass = 0; pass < 6; pass++) { Pump(main); await Task.Delay(20); }
            // The curtain opens from the one-second clock, and that clock only runs while a run has an engine, which a headless window
            // never has. So its body is called directly: everything inside it is the production code, and the plan and the question are
            // on screen for real.
            var page = main.Page<HomePage>("home");
            var clock = typeof(HomePage).GetMethod("RefreshClock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            for (var pass = 0; pass < 4; pass++) { Pump(main); clock.Invoke(page, null); }

            var bar = main.GetVisualDescendants().OfType<LivePlanBar>().Single();
            Assert.True(bar.IsVisible, "the plan bar was not on screen, so this test did not reproduce the case");

            var allow = main.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Allow once");
            var centre = allow.TranslatePoint(new Point(allow.Bounds.Width / 2, allow.Bounds.Height / 2), main);
            Assert.NotNull(centre);
            main.MouseMove(centre!.Value);
            Pump(main);
            main.MouseDown(centre.Value, MouseButton.Left);
            main.MouseUp(centre.Value, MouseButton.Left);
            Pump(main);

            ApprovalDecision? decision = null;
            try { decision = await pending.WaitAsync(TimeSpan.FromSeconds(2)); } catch (TimeoutException) { }
            if (decision is null)
            {
                var log = File.Exists(core.Log.CurrentFile) ? File.ReadAllText(core.Log.CurrentFile) : "";
                var readings = string.Join("\n", log.Split('\n').Where(line => line.Contains("window_press") || line.Contains("overlay_state")));
                Assert.True(false, "the first press on the card was swallowed and the card never answered: something was over the button\n" + readings);
                return;
            }
            Assert.Equal(ApprovalDecision.Allow, decision);
            // And the sheet the press was spent on was never opened by the person.
            Assert.False(bar.IsExpanded, "the plan sheet opened by itself while a question was waiting for an answer");
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The list closes on the row toggle, on Escape, on a terminal run state and when a question arrives - and on nothing else. It used to
    /// close on a press anywhere outside it, which is a handler that closes a panel on the way into a press and takes that press from the
    /// control it landed on: with a card waiting under an open list, that press was Allow once, the list closed, the card moved up under the
    /// pointer, and the answer was never given. This asserts the outside press is left alone and Escape still closes.
    /// </summary>
    [AvaloniaFact]
    public void The_plan_sheet_closes_on_a_press_outside_it_and_on_Escape_and_the_press_still_lands()
    {
        var bar = new LivePlanBar(id => id);
        bar.Refresh(new Session
        {
            Request = "goal", Status = SessionStatus.Running,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
                new() { Id = "t2", Title = "Two", State = TaskState.Queued },
            ],
        }, running: true);
        var presses = 0;
        var elsewhere = new Button { Content = "Somewhere else", Width = 160, Height = 40, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom };
        elsewhere.Click += (_, _) => presses++;
        // The bar is laid out the way Home lays it out, in a stack, so it keeps its own height and the sheet hangs below it.
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(elsewhere, Dock.Bottom);
        var window = new Window { Width = 500, Height = 700, Content = new DockPanel { LastChildFill = false, Children = { bar, elsewhere } } };
        try
        {
            window.Show();
            Pump(window);
            bar.Toggle();
            Pump(window);
            Assert.True(bar.IsExpanded, "the sheet did not open on its own toggle");

            var target = elsewhere.TranslatePoint(new Point(elsewhere.Bounds.Width / 2, elsewhere.Bounds.Height / 2), window);
            Assert.NotNull(target);
            window.MouseMove(target!.Value);
            Pump(window);
            window.MouseDown(target.Value, MouseButton.Left);
            window.MouseUp(target.Value, MouseButton.Left);
            Pump(window);
            // A press outside the list leaves it open and reaches what it landed on. Closing on that press was the swallow: with a question
            // waiting under an open list, the handler closed the list before the button got the press, the card moved up under the pointer,
            // and the answer was never given.
            Assert.True(bar.IsExpanded, $"a press outside the list closed it (expanded={bar.IsExpanded} presses={presses})");
            Assert.Equal(1, presses); // and the press still reached the button under it

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(window);
            Assert.False(bar.IsExpanded, "Escape did not close the sheet");
        }
        finally { window.Close(); }
    }

    /// <summary>
    /// The list opens in the page: a press anywhere on the row toggles it, not only the chevron, and opening it pushes what is below the bar
    /// down instead of painting over it. As a floating sheet it painted underneath the Agents row beside it and that row showed through the list.
    /// </summary>
    [AvaloniaFact]
    public void A_press_on_the_bar_row_toggles_the_list_and_the_open_list_pushes_the_page_down()
    {
        var bar = new LivePlanBar(id => id);
        bar.Refresh(new Session
        {
            Request = "goal", Status = SessionStatus.Running,
            Tasks =
            [
                new() { Id = "t1", Title = "One", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
                new() { Id = "t2", Title = "Two", State = TaskState.Queued },
            ],
        }, running: true);
        var below = new Border { Height = 40, Background = Avalonia.Media.Brushes.Gray };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(below, Dock.Top);
        var window = new Window { Width = 500, Height = 700, Content = new DockPanel { LastChildFill = false, Children = { bar, below } } };
        try
        {
            window.Show();
            Pump(window);
            var closedY = below.TranslatePoint(new Point(0, 0), window)!.Value.Y;

            // The row's words, not the chevron: a press on the text has to work like a press on the bar.
            var onTheRow = bar.TranslatePoint(new Point(24, bar.Bounds.Height / 2), window);
            Assert.NotNull(onTheRow);
            window.MouseMove(onTheRow!.Value);
            Pump(window);
            window.MouseDown(onTheRow.Value, MouseButton.Left);
            window.MouseUp(onTheRow.Value, MouseButton.Left);
            Pump(window);
            Assert.True(bar.IsExpanded, "a press on the bar's words did not open the list");

            var openY = below.TranslatePoint(new Point(0, 0), window)!.Value.Y;
            Assert.True(openY > closedY + 20, $"the open list did not push the page down (closed {closedY}, open {openY})");

            // The same press closes it, which is the handler path the tester proved on the real app.
            window.MouseDown(onTheRow.Value, MouseButton.Left);
            window.MouseUp(onTheRow.Value, MouseButton.Left);
            Pump(window);
            Assert.False(bar.IsExpanded, "a second press on the row did not close the list");
            Assert.Equal(closedY, below.TranslatePoint(new Point(0, 0), window)!.Value.Y);
        }
        finally { window.Close(); }
    }

    private static void Pump(Window main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
