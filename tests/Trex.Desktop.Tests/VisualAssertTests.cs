using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Xunit;
using Xunit.Sdk;

namespace Trex.Desktop.Tests;

/// <summary>The visual suites' checks catch a surface that renders nothing or is collapsed to zero size.</summary>
public sealed class VisualAssertTests
{
    private static Window Host(Control content)
    {
        var host = new Window { Width = 400, Height = 300, Background = Brushes.White, Content = content };
        host.Show();
        host.UpdateLayout();
        return host;
    }

    [AvaloniaFact]
    public void A_rendered_surface_with_text_passes()
    {
        var host = Host(new TextBlock { Text = "Placeholder heading", FontSize = 24, Foreground = Brushes.Black, Margin = new Avalonia.Thickness(20) });
        try { using var frame = host.CaptureRenderedFrame(); VisualAssert.Rendered(host, frame, "placeholder"); }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void A_surface_collapsed_to_zero_size_fails()
    {
        var collapsed = new Border { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = "Placeholder heading" } };
        var host = Host(collapsed);
        try
        {
            using var frame = host.CaptureRenderedFrame();
            Assert.ThrowsAny<XunitException>(() => VisualAssert.Rendered(host, frame, "collapsed"));
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void A_surface_that_renders_nothing_fails()
    {
        var host = Host(new Border());
        try
        {
            using var frame = host.CaptureRenderedFrame();
            Assert.ThrowsAny<XunitException>(() => VisualAssert.Rendered(host, frame, "blank"));
        }
        finally { host.Close(); }
    }
}
