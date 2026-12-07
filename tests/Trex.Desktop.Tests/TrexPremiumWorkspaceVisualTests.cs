using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexPremiumWorkspaceVisualTests
{
    [AvaloniaFact]
    public async Task Real_image_attachment_renders_at_compact_expanded_and_RTL_widths()
    {
        var repository = FindRepository();
        var path = Environment.GetEnvironmentVariable("TREX_UX_IMAGE_PATH")
            ?? Path.Combine(repository, "src", "Trex.Desktop", "Assets", "trex-source.png");
        Assert.True(File.Exists(path), "The selected real image must exist.");
        var root = Path.Combine(Path.GetTempPath(), "trex-premium-visual-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core); var main = new MainWindow(workspace);
        var page = new HomePage(main);
        var host = new Window { Content = page.View, Width = 900, Height = 850 };
        var previous = Application.Current!.RequestedThemeVariant;
        try
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
            page.AddAttachments([path]); host.Show(); host.UpdateLayout();
            var card = Assert.Single(host.GetVisualDescendants().OfType<AttachmentPreviewCard>());
            await card.Completion.WaitAsync(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken);
            Assert.Equal("Complete", card.PreviewState);
            Assert.Single(card.GetVisualDescendants().OfType<ImagePreview>());
            foreach (var width in new[] { 500, 1100 })
            foreach (var direction in new[] { FlowDirection.LeftToRight, FlowDirection.RightToLeft })
            {
                host.Width = width; host.FlowDirection = direction;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Assert.True(card.Bounds.Width > 100);
                Assert.True(card.Bounds.Width <= width);
                using var frame = host.CaptureRenderedFrame(); VisualAssert.Rendered(host, frame, "attachment");
                if (Environment.GetEnvironmentVariable("TREX_UX_EVIDENCE") is { Length: > 0 } output)
                {
                    Directory.CreateDirectory(output);
                    frame.Save(Path.Combine(output, $"attachment-{width}-{direction}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); Application.Current.RequestedThemeVariant = previous; }
    }

    private static string FindRepository()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Trex.slnx"))) return folder.FullName;
        throw new DirectoryNotFoundException("Could not locate the repository.");
    }
}
