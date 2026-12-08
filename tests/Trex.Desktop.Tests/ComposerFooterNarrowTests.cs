using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 38: at the narrowest window the composer footer must keep every chip on one line of text and the send button in view.
/// </summary>
public sealed class ComposerFooterNarrowTests
{
    [AvaloniaFact]
    public async Task Composer_footer_chips_do_not_wrap_their_text_at_the_narrowest_window()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-footer-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        var previous = Application.Current!.RequestedThemeVariant;
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        main.Width = main.MinWidth;
        main.Height = 800;
        try
        {
            main.Show();
            for (var i = 0; i < 20; i++) { main.UpdateLayout(); await Task.Delay(50); }
            Assert.Equal(720, main.Bounds.Width);
            var chips = main.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("chip") && b.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(chips);
            foreach (var chip in chips)
                foreach (var text in chip.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)))
                    Assert.True(text.Bounds.Height < text.FontSize * 2, $"'{text.Text}' wraps: height {text.Bounds.Height}");
            var output = Path.Combine(Path.GetTempPath(), "trex-footer-frames");
            Directory.CreateDirectory(output);
            using var frame = main.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(output, "footer-720.png"), PngBitmapEncoderOptions.Default);
        }
        finally { Application.Current.RequestedThemeVariant = previous; main.Close(); workspace.Shutdown(); }
    }
}
