using System.Text.Json;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frame harness for the Home page notices. Renders the real page through Avalonia's headless Skia renderer and writes PNGs,
/// so a layout change is judged from a picture of the actual window rather than from a description. Skipped unless
/// TREX_HOME_FRAMES_OUT is set.
/// </summary>
public sealed class HomeNoticeFrames
{
    [AvaloniaFact]
    public void Render_home_notice_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_HOME_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var label = Environment.GetEnvironmentVariable("TREX_HOME_FRAMES_LABEL") ?? "frame";

        var root = Path.Combine(Path.GetTempPath(), "trex-home-frames-" + Guid.NewGuid().ToString("N"));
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
            foreach (var (width, height) in new[] { (1200, 820), (900, 700), (720, 700) })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = width, Height = height };
                main.Navigate("home");
                main.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                main.InvalidateMeasure();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                // Both frames show the same place on the page: the top of the run, not wherever the follow-scroll settled.
                if (Environment.GetEnvironmentVariable("TREX_HOME_FRAMES_DISCLOSE") == "1")
                {
                    var notice = main.GetVisualDescendants().OfType<Border>().FirstOrDefault(view => Avalonia.Automation.AutomationProperties.GetName(view) == "Folder trust");
                    var arrow = notice?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == Trex.Desktop.Ui.Disclosure.ArrowName);
                    arrow?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    main.UpdateLayout();
                }
                var follow = main.GetVisualDescendants().OfType<Trex.Desktop.Ui.FollowScrollView>().FirstOrDefault(view => view.Name == "ConversationFollow");
                if (follow is not null) { follow.Scroll.Offset = new Vector(0, 0); follow.JumpToLatestButton.IsVisible = false; }
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                // Let the follow-scroll animation settle before the frame is taken, so the picture shows where the page rests.
                for (var settle = 0; settle < 12; settle++) { Thread.Sleep(40); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
                if (follow is not null) { follow.Scroll.Offset = new Vector(0, 0); follow.JumpToLatestButton.IsVisible = false; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
                // One warm render: text that was laid out in this pass is fully drawn in the frame that is kept.
                using (var warm = main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                var file = $"{label}-{theme.Key}-{width}.png";
                bitmap!.Save(Path.Combine(output, file), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                written.Add(new { file, width, height, theme = theme.Key.ToString() });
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
            Team = "Software Engineering", Agents = ["Frame fixture"],
        };
        void Add(string id, RuntimeEventKind kind, string title, string detail = "", string path = "", string agent = "Frame fixture") =>
            RuntimeEvents.Append(session, new()
            {
                Id = id, Kind = kind, Source = RuntimeEventSource.Synthetic, Agent = agent, Provider = "Synthetic provider", Model = "Fixture model",
                RunId = "frame-run", TaskId = "frame-task", ParentId = kind == RuntimeEventKind.AgentStarted ? "" : "frame-agent",
                Title = title, Detail = detail, Path = path,
            });
        Add("frame-request", RuntimeEventKind.RequestStarted, "Add a line to note.txt", "Synthetic frame fixture; no provider ran.");
        Add("frame-agent", RuntimeEventKind.AgentStarted, "Frame fixture started working");
        Add("frame-file-1", RuntimeEventKind.FileRead, "Read note.txt", path: "note.txt");
        Add("frame-write-1", RuntimeEventKind.FileChanged, "Wrote note.txt", path: "note.txt");
        // A longer run, so a frame can show what the transcript does where the composer begins.
        if (Environment.GetEnvironmentVariable("TREX_HOME_FRAMES_LONG") == "1")
            for (var index = 0; index < 24; index++)
                Add("frame-more-" + index, index % 3 == 0 ? RuntimeEventKind.CommandCompleted : RuntimeEventKind.FileRead, "Checked item " + index + " of the review", path: "note.txt");
        return session;
    }
}
