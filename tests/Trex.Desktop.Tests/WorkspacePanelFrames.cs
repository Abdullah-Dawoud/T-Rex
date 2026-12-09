using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frame harness for the workspace side panel. Renders the real window with the panel open on one surface at a time and
/// writes PNGs, so the panel is judged from a picture of the actual app. Skipped unless TREX_PANEL_FRAMES_OUT is set.
/// Surfaces come from TREX_PANEL_FRAMES_SURFACES (comma separated, default "Usage,Graph").
/// </summary>
public sealed class WorkspacePanelFrames
{
    [AvaloniaFact]
    public void Render_workspace_panel_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_PANEL_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_PANEL_FRAMES_LABEL") ?? "panel";
        var surfaces = (Environment.GetEnvironmentVariable("TREX_PANEL_FRAMES_SURFACES") ?? "Usage,Graph")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => Enum.Parse<WorkspaceSurface>(name)).ToArray();

        var root = Path.Combine(Path.GetTempPath(), "trex-panel-frames-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "note.txt"), "hello from trex\n");
        File.WriteAllText(Path.Combine(project, "README.md"), "# project\n");

        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        var session = Fixture();
        workspace.ShowSession(session);

        var originalTheme = Application.Current!.RequestedThemeVariant;
        var written = new List<object>();
        try
        {
            foreach (var surface in surfaces)
            foreach (var (width, height) in new[] { (1200, 820), (900, 700), (720, 700) })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = width, Height = height };
                main.Navigate("home");
                main.SetPanelOpen(true);
                main.Show();
                main.ShowSurface(surface);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                main.InvalidateMeasure();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                for (var settle = 0; settle < 10; settle++) { Thread.Sleep(30); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
                using (var warm = main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                var file = $"{label}-{surface}-{theme.Key}-{width}.png";
                bitmap!.Save(Path.Combine(output, file), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                written.Add(new { file, surface = surface.ToString(), width, height, theme = theme.Key.ToString() });
                main.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
            File.WriteAllText(Path.Combine(output, label + "-frames.json"), JsonSerializer.Serialize(written, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static Session Fixture()
    {
        var session = new Session
        {
            Title = "Add a line to note.txt", Project = "project", Status = SessionStatus.Complete,
            Request = "Add a line to note.txt saying hello, then reply with one short sentence.",
            Team = "Software Engineering", Agents = ["Frame fixture", "Reviewer"],
        };
        void Add(string id, RuntimeEventKind kind, string title, string detail = "", string path = "", string agent = "Frame fixture", string model = "Fixture model", UsageReport? usage = null, double? seconds = null, string runId = "frame-run") =>
            RuntimeEvents.Append(session, new()
            {
                Id = id, Kind = kind, Source = RuntimeEventSource.Synthetic, Agent = agent, Provider = "Synthetic provider", Model = model,
                RunId = runId, TaskId = "frame-task", ParentId = kind == RuntimeEventKind.AgentStarted || usage is not null ? "" : "frame-agent",
                Title = title, Detail = detail, Path = path, Usage = usage, Seconds = seconds,
            });
        Add("frame-request", RuntimeEventKind.RequestStarted, "Add a line to note.txt", "Synthetic frame fixture; no provider ran.");
        Add("frame-agent", RuntimeEventKind.AgentStarted, "Frame fixture started working");
        Add("frame-file-1", RuntimeEventKind.FileRead, "Read note.txt", path: "note.txt");
        Add("frame-write-1", RuntimeEventKind.FileChanged, "Wrote note.txt", path: "note.txt");
        Add("frame-usage-1", RuntimeEventKind.UsageUpdated, "Reported usage", agent: "Frame fixture", model: "Fixture model", runId: "run-1",
            usage: new UsageReport { InputTokens = 18400, OutputTokens = 2100, CachedInputTokens = 9600, CostUsd = 0.21m, RequestCount = 4, Source = "fixture" }, seconds: 12.4);
        Add("frame-usage-2", RuntimeEventKind.UsageUpdated, "Reported usage", agent: "Reviewer", model: "Fixture model mini", runId: "run-2",
            usage: new UsageReport { InputTokens = 7300, OutputTokens = 640, CostUsd = 0.04m, RequestCount = 2, Source = "fixture" }, seconds: 5.1);
        Add("frame-usage-3", RuntimeEventKind.UsageUpdated, "Reported usage", agent: "Reviewer", model: "Fixture model nano", runId: "run-3",
            usage: new UsageReport { InputTokens = 2100, OutputTokens = 180, RequestCount = 1, Source = "fixture" }, seconds: 1.9);
        return session;
    }
}
