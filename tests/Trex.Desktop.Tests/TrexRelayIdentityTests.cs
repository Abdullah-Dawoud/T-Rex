using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexTyrannosaurIdentityTests
{
    [AvaloniaFact]
    public void Active_brand_tracks_light_dark_and_high_contrast_surfaces()
    {
        var mark = new Trex.Desktop.Ui.BrandMark(26);
        var host = new Avalonia.Controls.Window { Width = 100, Height = 100, Content = mark, RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light };
        host.Show(); host.UpdateLayout();
        try
        {
            Assert.Equal("light", mark.Variant); var light = mark.Source;
            host.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; host.UpdateLayout();
            Assert.Equal("dark", mark.Variant); Assert.NotSame(light, mark.Source);
            host.RequestedThemeVariant = Trex.Desktop.App.HighContrast; host.UpdateLayout();
            Assert.Equal("dark", mark.Variant);
            host.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light; host.UpdateLayout(); Assert.Same(light, mark.Source);
        }
        finally { host.Close(); }
    }
    [AvaloniaFact]
    public void Small_marks_draw_the_optical_asset_and_large_marks_draw_the_master()
    {
        // The header and the sidebar draw the mark at 26px, where the master's thin strokes and inner detail blur into grey. Below the
        // optical threshold the mark must come from the 32px optical asset; above it, from the untouched 256px master. The pixels the
        // mark loads are the evidence, not the method that chose them.
        foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            var small = new Trex.Desktop.Ui.BrandMark(26);
            var large = new Trex.Desktop.Ui.BrandMark(72);
            var host = new Avalonia.Controls.Window { Width = 200, Height = 200, Content = new Avalonia.Controls.StackPanel { Children = { small, large } }, RequestedThemeVariant = theme };
            host.Show(); host.UpdateLayout();
            try
            {
                Assert.Equal(new PixelSize(32, 32), ((Avalonia.Media.Imaging.Bitmap)small.Source!).PixelSize);
                Assert.Equal(new PixelSize(256, 256), ((Avalonia.Media.Imaging.Bitmap)large.Source!).PixelSize);
                Assert.NotSame(small.Source, large.Source);
            }
            finally { host.Close(); }
        }
    }

    [AvaloniaFact]
    public void Native_rasters_preserve_transparent_replacement_artwork_at_uniform_sizes()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        // Authoring evidence belongs in the checkout, not in the portable payload.
        using var source = File.OpenRead(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Assets", "trex-source.png"));
        using var sourceMemory = new MemoryStream();
        source.CopyTo(sourceMemory);
        var sourceBytes = sourceMemory.ToArray();
        Assert.Equal("6093630723E41250BE7421132FE62507B49A5853E1EFB18FFDD9C81944327102", Convert.ToHexString(SHA256.HashData(sourceBytes)));
        using var sourceBitmap = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(sourceBytes));
        Assert.Equal(new PixelSize(1254, 1254), sourceBitmap.PixelSize);

        foreach (var variant in new[] { "trex", "trex-light", "trex-dark" })
        foreach (var size in new[] { 16, 24, 32, 48, 64, 128, 256, 512 })
        {
            using var stream = AssetLoader.Open(new Uri($"avares://T-Rex/Assets/{variant}-{size}.png"));
            using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
            Assert.Equal(new PixelSize(size, size), bitmap.PixelSize);
            var pixels = Marshal.AllocHGlobal(size * size * 4);
            try
            {
                bitmap.CopyPixels(new PixelRect(0, 0, size, size), pixels, size * size * 4, size * 4);
                Assert.Equal((byte)0, Marshal.ReadByte(pixels, 3));
                Assert.Equal((byte)0, Marshal.ReadByte(pixels, size * size * 4 - 1));
                Assert.True(Marshal.ReadByte(pixels, ((size / 2) * size + size / 2) * 4 + 3) > 200,
                    "The logo foreground must remain visible while the surrounding canvas is transparent.");
            }
            finally { Marshal.FreeHGlobal(pixels); }
        }
    }

    [AvaloniaFact]
    public void Portable_payload_contains_active_brand_assets_without_historical_marks_or_authoring_metadata()
    {
        var portable = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Any(item => item.Key == "TrexPortablePackage" && item.Value == "true");
        if (!portable) return;
        var resources = AssetLoader.GetAssets(new Uri("avares://T-Rex/Assets"), null).Select(uri => uri.AbsolutePath).ToArray();
        Assert.Contains(resources, path => path.EndsWith("/trex-256.png", StringComparison.Ordinal));
        Assert.DoesNotContain(resources, path => path.Contains("/agex", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/tirex", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/trex-source.png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
    }
}
