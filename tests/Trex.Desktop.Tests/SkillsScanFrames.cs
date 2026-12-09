using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames for the scan line on a skill card: the real Skills page, where every entry tonight carries no scan yet so the card has
/// to say so plainly, and a card at its real 340-pixel width carrying a current scan line, so the question "does the line fit or
/// wrap" is answered by a picture. Skipped unless TREX_SKILLS_SCAN_FRAMES_OUT is set.
/// </summary>
public sealed class SkillsScanFrames
{
    [AvaloniaFact]
    public void Render_scan_line_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_SKILLS_SCAN_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var root = Path.Combine(Path.GetTempPath(), "trex-skills-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var originalTheme = Application.Current!.RequestedThemeVariant;
        try
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            var main = new MainWindow(workspace) { Width = 1356, Height = 900 };
            main.Navigate("skills");
            main.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            using (main.CaptureRenderedFrame()) { }
            main.InvalidateVisual();
            main.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            using var frame = main.CaptureRenderedFrame();
            frame!.Save(Path.Combine(output, "skills-page.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            main.Close();

            var card = Kit.Card(Kit.Column(8,
                Kit.Text("Spec-Driven Development (GitHub Spec Kit)", "subtitle"),
                Kit.Text("Scanned · Cisco Skill Scanner 2.3.2 · commit 1843d18 · 0 high, 2 medium, 1 low · reviewed", "caption"),
                Kit.Text("Not scanned.", "caption")));
            card.Width = 340;
            var window = new Window { Width = 400, Height = 220, Content = new Border { Padding = new Thickness(16), Child = card } };
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using (window.CaptureRenderedFrame()) { }
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var cardFrame = window.CaptureRenderedFrame();
            cardFrame!.Save(Path.Combine(output, "card-340.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            window.Close();
        }
        finally
        {
            Application.Current.RequestedThemeVariant = originalTheme;
            workspace.Shutdown();
        }
    }
}
