using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Trex.Desktop.Ui;

/// <summary>
/// The mouse wheel scrolls any region that only overflows sideways: wheel up scrolls right, wheel down scrolls left.
/// A region that also scrolls vertically keeps its normal wheel behavior.
/// </summary>
public static class WheelScroll
{
    private static bool _registered;
    private const double Step = 56;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        InputElement.PointerWheelChangedEvent.AddClassHandler<ScrollViewer>(OnWheel, RoutingStrategies.Bubble);
    }

    /// <summary>The new horizontal offset for one wheel event, or null when this wheel event must not scroll sideways.</summary>
    internal static double? NextOffset(Size extent, Size viewport, Vector offset, Vector wheel)
    {
        var sideways = extent.Width - viewport.Width > 0.5;
        var vertical = extent.Height - viewport.Height > 0.5;
        if (!sideways || vertical || wheel.Y == 0) return null;
        return Math.Clamp(offset.X + wheel.Y * Step, 0, extent.Width - viewport.Width);
    }

    /// <summary>
    /// A control that must never change value from the wheel. The tester scrolled the Permissions window with the pointer over a saved approval's scope
    /// dropdown and the dropdown changed the saved permission on the way past, with no Done press and no trace. The tunnel handler marks the event
    /// handled before the control's own handler can run, so the wheel cannot alter a value; a person scrolls with the wheel anywhere else in the window
    /// or with the scrollbar.
    /// </summary>
    public static void NoWheel(Control control) =>
        control.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);

    private static void OnWheel(ScrollViewer viewer, PointerWheelEventArgs e)
    {
        if (e.Handled) return;
        if (NextOffset(viewer.Extent, viewer.Viewport, viewer.Offset, e.Delta) is not { } x) return;
        viewer.Offset = new Vector(x, viewer.Offset.Y);
        e.Handled = true;
    }
}
