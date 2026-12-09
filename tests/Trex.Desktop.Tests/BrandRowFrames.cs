using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>1x frames of the sidebar brand row (mark beside the word) at 26 and 32 px, light and dark. Skipped unless TREX_BRANDROW_FRAMES_OUT is set.</summary>
public sealed class BrandRowFrames
{
    [AvaloniaFact]
    public void Render_brand_row_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_BRANDROW_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current.RequestedThemeVariant = theme;
                var rows = new StackPanel { Spacing = 14, Margin = new Thickness(16) };
                foreach (var size in new[] { 26, 32 })
                    rows.Children.Add(Kit.Row(10, new BrandMark(size), Kit.Text(Trex.Core.TrexInfo.DisplayName, "subtitle")));
                var host = new Window
                {
                    Width = 220, Height = 130, RequestedThemeVariant = theme,
                    Content = new Border { Background = theme == ThemeVariant.Dark ? Avalonia.Media.Brushes.Black : Avalonia.Media.Brushes.White, Child = rows }
                };
                host.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                using (host.CaptureRenderedFrame()) { }
                host.InvalidateVisual(); host.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = host.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"brandrow-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                host.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = original; }
    }
}
