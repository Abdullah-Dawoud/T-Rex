using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for the Task graph tab: what a person actually sees when they open it, so a change to what leads the view is judged
/// from a picture rather than a description. Skipped unless TREX_TASK_GRAPH_FRAMES_OUT is set.
/// </summary>
public sealed class TaskGraphFrames
{
    [AvaloniaFact]
    public void Render_task_graph_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_TASK_GRAPH_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_TASK_GRAPH_FRAMES_LABEL") ?? "before";

        var root = Path.Combine(Path.GetTempPath(), "trex-task-graph-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "trex-demo");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        var session = new Session { Status = SessionStatus.Complete, Request = "List the files in this project" };
        session.Tasks.Add(new TaskItem { Id = "t1", Title = "List the files", Agent = "OpenCode", State = TaskState.Done });
        RuntimeEvents.Append(session, new()
        {
            Kind = RuntimeEventKind.AgentStarted, Title = "OpenCode started working", Agent = "OpenCode", RunId = "run-1",
            Source = RuntimeEventSource.Provider, TaskId = "t1",
        });
        RuntimeEvents.Append(session, new()
        {
            Kind = RuntimeEventKind.ToolCompleted, NativeType = "tool", NativeId = "tool-0", Title = "ls", Agent = "OpenCode",
            RunId = "run-1", Source = RuntimeEventSource.Provider, TaskId = "t1", State = "Completed",
        });
        workspace.ShowSession(session);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
                main.Show();
                main.Navigate("room");
                main.Page<RoomPage>("room").ShowTaskGraph();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{label}-task-graph-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = originalTheme; workspace.Shutdown(); }
    }
}
