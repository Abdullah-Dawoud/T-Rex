using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Rendering;

namespace Trex.Desktop.Ui;

/// <summary>
/// Middle-click auto-scroll, as in Windows and Chromium apps. Click the wheel button over a scrollable area: an anchor appears,
/// and moving the mouse away from it scrolls that way, faster the farther it moves. Click again, press Esc or any other button to stop.
/// Holding the button and releasing after a drag also stops it. Text boxes, the 3D viewer and web views keep their own middle-button behaviour.
/// </summary>
public sealed class MiddleAutoScroll
{
    private const double DeadZone = 12, Speed = .32, MaxStep = 70;
    private readonly Window _window;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private ScrollViewer? _target;
    private Point _anchor, _pointer;
    private DateTime _startedAt;
    private Control? _marker;
    private Visual? _markerHost;
    private Cursor? _previousCursor;

    private MiddleAutoScroll(Window window) { _window = window; _timer.Tick += (_, _) => Step(); }

    public bool Active => _target is not null;

    public static MiddleAutoScroll Attach(Window window)
    {
        var scroller = new MiddleAutoScroll(window);
        window.AddHandler(InputElement.PointerPressedEvent, scroller.OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerMovedEvent, scroller.OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, scroller.OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (scroller.Active && e.Key == Key.Escape) { scroller.Stop(); e.Handled = true; } }, RoutingStrategies.Tunnel);
        window.Deactivated += (_, _) => scroller.Stop();
        return scroller;
    }

    /// <summary>The scroll area that would move for a click on this control, or null when middle-click belongs to something else.</summary>
    internal static ScrollViewer? TargetFor(Visual? source)
    {
        for (var visual = source; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is TextBox or NativeWebView || visual.GetType().Name is "MeshPreview" or "NexusCanvas" or "ImagePreview" or "TerminalControl") return null;
            if (visual is ScrollViewer viewer && (viewer.Extent.Height > viewer.Viewport.Height + 1 || viewer.Extent.Width > viewer.Viewport.Width + 1)) return viewer;
        }
        return null;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(_window).Properties;
        if (Active) { Stop(); if (properties.IsMiddleButtonPressed) e.Handled = true; return; }
        if (!properties.IsMiddleButtonPressed) return;
        if (TargetFor(e.Source as Visual) is not { } target) return;
        _target = target;
        _anchor = _pointer = e.GetPosition(_window);
        _startedAt = DateTime.UtcNow;
        _previousCursor = _window.Cursor;
        _window.Cursor = new Cursor(StandardCursorType.SizeAll);
        ShowMarker();
        _timer.Start();
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e) { if (Active) _pointer = e.GetPosition(_window); }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Hold mode: a drag that is released ends the scroll. A quick click leaves it running until the next click.
        if (Active && e.InitialPressMouseButton == MouseButton.Middle && DateTime.UtcNow - _startedAt > TimeSpan.FromMilliseconds(350)
            && Math.Abs(_pointer.Y - _anchor.Y) + Math.Abs(_pointer.X - _anchor.X) > DeadZone) Stop();
    }

    private static double Velocity(double distance)
    {
        var beyond = Math.Abs(distance) - DeadZone;
        return beyond <= 0 ? 0 : Math.Sign(distance) * Math.Min(MaxStep, beyond * Speed);
    }

    private void Step()
    {
        if (_target is not { } target || !target.IsAttachedToVisualTree()) { Stop(); return; }
        var dy = Velocity(_pointer.Y - _anchor.Y);
        var dx = Velocity(_pointer.X - _anchor.X);
        if (dy == 0 && dx == 0) return;
        var maxY = Math.Max(0, target.Extent.Height - target.Viewport.Height);
        var maxX = Math.Max(0, target.Extent.Width - target.Viewport.Width);
        target.Offset = new Vector(Math.Clamp(target.Offset.X + (maxX > 0 ? dx : 0), 0, maxX), Math.Clamp(target.Offset.Y + dy, 0, maxY));
    }

    public void Stop()
    {
        if (_target is null) return;
        _timer.Stop();
        _target = null;
        _window.Cursor = _previousCursor;
        if (_marker is not null && _markerHost is Panel panel) panel.Children.Remove(_marker);
        _marker = null; _markerHost = null;
    }

    private void ShowMarker()
    {
        if (_window.Content is not Panel host) return;
        var glyph = new TextBlock { Text = "⬍", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.Res(TextBlock.ForegroundProperty, "AccentBrush");
        var marker = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1.5), Child = glyph, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(_anchor.X - 13, _anchor.Y - 13, 0, 0),
        };
        marker.Res(Border.BorderBrushProperty, "AccentBrush");
        marker.Res(Border.BackgroundProperty, "SurfaceBrush");
        Avalonia.Automation.AutomationProperties.SetName(marker, "Auto-scroll anchor");
        host.Children.Add(marker);
        _marker = marker; _markerHost = host;
    }
}
