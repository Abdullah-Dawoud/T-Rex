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

    /// <summary>
    /// The contrast ratio between the lightest and the darkest pixel inside a rectangle of the rendered frame (WCAG relative luminance). Used for a
    /// label against the surface it is drawn on: 4.5:1 is the WCAG AA floor for normal text, 7:1 for AAA.
    /// </summary>
    internal static double Contrast(Bitmap frame, Window window, Control control)
    {
        var origin = control.TranslatePoint(new Point(0, 0), window) ?? new Point(0, 0);
        var scale = frame.PixelSize.Width / Math.Max(1, window.Bounds.Width);
        var x = (int)Math.Round(origin.X * scale);
        var y = (int)Math.Round(origin.Y * scale);
        var w = Math.Max(1, (int)Math.Round(control.Bounds.Width * scale));
        var h = Math.Max(1, (int)Math.Round(control.Bounds.Height * scale));
        var size = frame.PixelSize;
        x = Math.Clamp(x, 0, Math.Max(0, size.Width - 1));
        y = Math.Clamp(y, 0, Math.Max(0, size.Height - 1));
        w = Math.Min(w, size.Width - x);
        h = Math.Min(h, size.Height - y);
        var stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { frame.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, stride); }
        finally { handle.Free(); }
        double darkest = 1, lightest = 0;
        string darkHex = "", lightHex = "";
        for (var row = y; row < y + h; row++)
            for (var column = x; column < x + w; column++)
            {
                var offset = row * stride + column * 4;
                // Premultiplied BGRA from the frame; the surfaces here are opaque, so the channels are the colour.
                var b = pixels[offset] / 255.0; var g = pixels[offset + 1] / 255.0; var r = pixels[offset + 2] / 255.0;
                var luminance = 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
                var hex = $"#{pixels[offset + 2]:X2}{pixels[offset + 1]:X2}{pixels[offset]:X2}";
                if (luminance < darkest) { darkest = luminance; darkHex = hex; }
                if (luminance > lightest) { lightest = luminance; lightHex = hex; }
            }
        LastDark = darkHex; LastLight = lightHex;
        return (lightest + 0.05) / (darkest + 0.05);
    }

    /// <summary>The darkest and lightest colours found by the last <see cref="Contrast"/> call, for reporting a measurement.</summary>
    internal static string LastDark { get; private set; } = "";
    internal static string LastLight { get; private set; } = "";

    private static double Linear(double channel) => channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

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
