using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>What an agent waits for is on screen: which command, how far, how long, and that it goes on by itself.</summary>
public sealed class RunningWorkViewTests
{
    private static readonly string? Frames = Environment.GetEnvironmentVariable("TREX_RUNNING_FRAMES_OUT") is { Length: > 0 } folder ? folder : null;
    private static readonly DateTimeOffset Began = DateTimeOffset.UtcNow.AddMinutes(-11);

    private static RunningCommand Download(long bytes) => new("run/a", "Claude Code", "Install PyTorch with CUDA support", "pip install torch", Began, "1.6/2.5 GB", true, true,
        [new RunningDownload(@"C:\cache\torch-2.6.0+cu124-cp311-win_amd64.whl", "torch-2.6.0+cu124-cp311-win_amd64.whl", bytes, 2_532_300_000, 2_400_000)]);
    private static readonly RunningCommand Tests = new("run/b", "Claude Code", "Run the test suite", "npm test", DateTimeOffset.UtcNow.AddSeconds(-48), "  ✓ 212 of 340 tests passed", false, true, []);

    private static void Settle(Window window) { for (var i = 0; i < 4; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); } }
    private static string Words(Visual view) => string.Join("\n", view.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));

    private static void Picture(Window window, string name)
    {
        if (Frames is null) return;
        Directory.CreateDirectory(Frames);
        Settle(window);
        using (window.CaptureRenderedFrame()) { }
        window.InvalidateVisual(); Settle(window);
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(Frames, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static (Workspace Workspace, TrexCore Core) New()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-running-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.EnabledAgents = []; core.Settings.CheckForUpdates = false;
        return (new Workspace(core, null), core);
    }

    [AvaloniaFact]
    public void The_list_names_each_command_its_progress_and_what_happens_next()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        IReadOnlyList<RunningCommand> commands = [Download(1_600_000_000), Tests];
        var stopped = "";
        var view = new RunningWorkView(() => commands, id => { stopped = id; return true; });
        var (workspace, _) = New();
        var header = new LiveActivityHeader(workspace);
        header.Apply(true, false, SessionStatus.Running, "", "Ran pip", 9, TimeSpan.FromMinutes(12), TimeSpan.FromMinutes(6), commands: commands);
        var window = new Window { Width = 760, Height = 380, Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { header, view } } };
        try
        {
            window.Show(); Settle(window);
            Picture(window, "running-dark");
            var words = Words(window);
            Assert.Contains("Downloading", words);
            Assert.Contains("1.6 GB of 2.53 GB · 63% · 2.4 MB/s · about 7 min left", words);
            Assert.Contains("Claude Code then goes on by itself", words);
            Assert.Contains("212 of 340", words);
            Assert.DoesNotContain("quiet", words, StringComparison.OrdinalIgnoreCase);
            view.GetVisualDescendants().OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("run/a", stopped);

            commands = [Tests];
            view.Refresh(); Settle(window);
            Assert.DoesNotContain("torch", Words(view));
            Assert.Contains("goes on by itself when this finishes", Words(view));
            commands = [];
            view.Refresh();
            Assert.False(view.IsVisible);
        }
        finally { window.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Downloads_show_an_agents_files_with_size_speed_and_an_end()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var (workspace, core) = New();
        var agents = new AgentDownloads(core.Downloads);
        var model = new RunningCommand("run/c", "Codex", "Get the speech model", "hf download", Began, "", false, true,
            [new RunningDownload(@"C:\hub\models--SWivid--Habibi-TTS\blobs\9f2c", "SWivid/Habibi-TTS", 1_350_000_000, 1_351_000_000, 9_000_000, "https://huggingface.co/SWivid/Habibi-TTS")]);
        agents.Follow("s", [Download(1_600_000_000), model], _ => true);
        agents.Follow("s", [Download(1_650_000_000)], _ => true);
        var failed = core.Downloads.RegisterExternalOperation("x", "Image tools", "Needed to edit pictures", "ImageMagick", new Uri("https://example.org/im"), null, Path.Combine(core.Platform.Paths.DataRoot, "im"));
        failed.Fail("The publisher's server did not answer.");
        var window = new MainWindow(workspace) { Width = 1180, Height = 900 };
        try
        {
            window.Show(); window.Navigate("downloads"); Settle(window);
            Picture(window, "downloads-dark");
            var page = window.Page<DownloadsPage>("downloads").View;
            var words = Words(page);
            Assert.Contains("1.65 GB of 2.53 GB · 65% · 2.4 MB/s", words);
            Assert.Contains("Claude Code · Install PyTorch with CUDA support", words);
            Assert.Contains("SWivid/Habibi-TTS", words);
            Assert.Contains("1.35 GB", words);
            Assert.Contains("Needs attention 1", words);
            Assert.DoesNotContain("GiB", words);
            Assert.DoesNotContain("unknown", words);
            window.Width = 620; Settle(window);
            Picture(window, "downloads-narrow-dark");
        }
        finally { window.Close(); workspace.Shutdown(); }
    }
}
