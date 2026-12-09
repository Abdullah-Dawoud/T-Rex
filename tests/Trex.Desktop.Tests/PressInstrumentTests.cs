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

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
