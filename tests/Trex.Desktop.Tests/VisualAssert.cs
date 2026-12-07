using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Measurable checks for a rendered surface, used by the visual suites in place of "the frame is not null": the frame has pixels and
/// is not one flat colour, the window's content has a non-zero size, and visible text with a non-zero size is on screen.
/// </summary>
internal static class VisualAssert
{
    public static void Rendered(TopLevel host, Bitmap? frame, string what)
    {
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0, $"{what}: the rendered frame is empty.");
        var content = host.Content as Control ?? host;
        Assert.True(content.Bounds.Width >= 1 && content.Bounds.Height >= 1, $"{what}: the content has no size ({content.Bounds.Size}).");
        Assert.True(host.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text)
            && text.Bounds.Width >= 1 && text.Bounds.Height >= 1), $"{what}: no visible text was rendered.");
        Assert.True(DistinctColours(frame) >= 2, $"{what}: the rendered frame is a single flat colour.");
    }

    /// <summary>The number of distinct colours in the frame, counted up to 16.</summary>
    internal static int DistinctColours(Bitmap frame)
    {
        var size = frame.PixelSize;
        var stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { frame.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, stride); }
        finally { handle.Free(); }
        var colours = new HashSet<int>();
        for (var offset = 0; offset + 4 <= pixels.Length && colours.Count < 16; offset += 4) colours.Add(BitConverter.ToInt32(pixels, offset));
        return colours.Count;
    }
}
