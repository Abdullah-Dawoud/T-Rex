using Trex.Core;
using Trex.Core.Attachments;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexAttachmentCardTests
{
    [AvaloniaFact]
    public async Task Image_card_decodes_local_pixels_and_opens_larger_preview()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "image.png");
        await File.WriteAllBytesAsync(path, StaticSvgRenderer.Render("<svg width='640' height='320'><rect width='640' height='320' fill='#0000ff'/></svg>", default));
        var core = new TrexCore(PlatformFactory.Create(root));
        var opened = false;
        using var card = new AttachmentPreviewCard(core, new() { Path = path, Name = "image.png", Kind = AttachmentKind.Image }, () => opened = true);
        card.Start(); await card.Completion;
        Assert.Equal("Complete", card.PreviewState);
        Assert.Single(card.GetLogicalDescendants().OfType<ImagePreview>());
        var button = Assert.Single(card.GetLogicalDescendants().OfType<Button>());
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(opened);
        card.Dispose(); Directory.Delete(root, true);
    }

    [AvaloniaFact]
    public async Task Missing_corrupt_and_disallowed_files_have_terminal_fallbacks()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(root));
        foreach (var name in new[] { "missing.png", "corrupt.png", "blocked.png" })
        {
            var path = Path.Combine(root, name);
            if (name != "missing.png") await File.WriteAllTextAsync(path, "not image data");
            core.Settings.Permissions.ReadFiles = name != "blocked.png";
            using var card = new AttachmentPreviewCard(core, new() { Path = path, Name = name, Kind = AttachmentKind.Image }, () => { });
            card.Start(); await card.Completion;
            Assert.Equal("Unavailable", card.PreviewState);
            Assert.Empty(card.GetLogicalDescendants().OfType<ImagePreview>());
        }
        Directory.Delete(root, true);
    }

    [AvaloniaFact]
    public async Task Cancellation_discards_stale_completion_and_reopening_retries()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "text.txt"); await File.WriteAllTextAsync(path, "hello");
        var core = new TrexCore(PlatformFactory.Create(root));
        using var card = new AttachmentPreviewCard(core, new() { Path = path, Name = "text.txt", Kind = AttachmentKind.Text }, () => { });
        card.Start(); var first = card.Completion; card.Dispose(); await first;
        Assert.Equal("Cancelled", card.PreviewState);
        card.Start(); await card.Completion;
        Assert.Equal("Complete", card.PreviewState);
        card.Dispose(); Directory.Delete(root, true);
    }
}
