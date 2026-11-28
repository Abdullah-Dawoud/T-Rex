using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>A small rotating arc that shows work is running. It stops turning when the system asks for reduced motion and while it is not on screen.</summary>
public sealed class BusySpinner : Control
{
    private readonly DispatcherTimer _timer;
    private double _angle;

    public BusySpinner(double size = 16)
    {
        Width = Height = size;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(45), DispatcherPriority.Render, (_, _) => { _angle = (_angle + 28) % 360; InvalidateVisual(); });
        Avalonia.Automation.AutomationProperties.SetName(this, "Working");
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TextShimmer.MotionEnabled) _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var brush = this.TryFindResource("AccentBrush", ActualThemeVariant, out var found) && found is IBrush accent ? accent : Brushes.Gray;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var radius = size / 2 - 1.5;
        if (radius <= 0) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - radius), false);
            ctx.ArcTo(new Point(center.X + radius, center.Y), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            ctx.ArcTo(new Point(center.X, center.Y + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            ctx.ArcTo(new Point(center.X - radius, center.Y), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
        }
        var rotation = Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateRotation(_angle * Math.PI / 180) * Matrix.CreateTranslation(center.X, center.Y);
        using (context.PushTransform(rotation))
            context.DrawGeometry(null, new Pen(brush, 2.2, lineCap: PenLineCap.Round), geometry);
    }
}
