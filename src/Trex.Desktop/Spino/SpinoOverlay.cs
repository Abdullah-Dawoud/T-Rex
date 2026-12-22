using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Spino;

/// <summary>
/// Spino's own pointer: an orange arrow with a "Spino" tag, separate from the person's mouse, so it looks like a second person working
/// on the same screen. While Spino uses the mouse it rides on the real pointer, read live, and a control pressed without the mouse gets a
/// pulse where it was pressed; with it, a line saying
/// what it is doing ("بيرسم دايرة"). It can't be clicked: clicks go through it to the app underneath. Windows only.
/// </summary>
public sealed class SpinoOverlay : SpinoFloatingWindow
{
    private const int Size = 240;
    /// <summary>Spino's colour, unlike any system pointer, so the two are never confused.</summary>
    public static readonly Color PointerColor = Color.Parse("#FF7A3D");
    private readonly TextBlock _caption;
    private readonly Border _pulse;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private DateTime _until = DateTime.MinValue;
    private (double X, double Y) _at;
    private bool _placed;
    private List<(double X, double Y)> _route = [];
    private DateTime _routeStart;
    private TimeSpan _routeLength;
    private DateTime _pulseAt = DateTime.MinValue;

    public SpinoOverlay()
    {
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Width = Size;
        Height = Size;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        IsHitTestVisible = false;
        var color = new SolidColorBrush(PointerColor);
        // The arrow's tip is the window's centre, which is the point Spino acts on.
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,22 L6,16.5 L10.5,26 L14.5,24 L10,15 L17.5,15 Z"),
            Fill = color, Stroke = Brushes.White, StrokeThickness = 1.6, StrokeJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { BlurRadius = 6, OffsetX = 0, OffsetY = 1, Color = Color.Parse("#66000000") },
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(Size / 2.0, Size / 2.0, 0, 0),
        };
        var tag = new Border
        {
            Background = color, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(Size / 2.0 + 16, Size / 2.0 + 20, 0, 0),
            Child = new TextBlock { Text = "Spino", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
        };
        _pulse = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(3), BorderBrush = color,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(Size / 2.0 - 17, Size / 2.0 - 17, 0, 0),
            Opacity = 0,
        };
        _caption = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
        var label = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6111520")), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Size / 2.0 + 46, 0, 0),
            Child = _caption,
        };
        Content = new Grid { Children = { _pulse, arrow, tag, label } };
        _tick.Tick += (_, _) => Step();
        Opened += (_, _) => MakeClickThrough();
    }

    /// <summary>Where Spino's pointer is now (screen pixels).</summary>
    public (double X, double Y) At => _at;

    /// <summary>Shows Spino's pointer for a moment (renewed by each action), with what Spino is doing.</summary>
    public void Flash(string caption, TimeSpan forHowLong)
    {
        if (!OperatingSystem.IsWindows()) return;
        _caption.Text = caption;
        _caption.FlowDirection = caption.Any(c => c is >= '\u0600' and <= '\u06FF') ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Keep(forHowLong);
    }

    private volatile bool _follow;
    private DateTime _followSince;
    private bool _working;

    /// <summary>
    /// While Spino works on a request the pointer and its line stay on screen between steps (where the last step left it, saying what
    /// it did last), so the person always sees that Spino is at work and what it is doing. False lets it fade a moment later.
    /// </summary>
    public void Working(bool working)
    {
        if (!OperatingSystem.IsWindows()) return;
        _working = working;
        if (working) Keep(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// While a step that uses the mouse runs, the label rides on the real mouse pointer, read live: it moves exactly when and where the
    /// real pointer moves (a drawing is drawn by the real mouse, and the label is on it as it draws), never replayed afterwards.
    /// </summary>
    public void FollowCursor()
    {
        if (!OperatingSystem.IsWindows()) return;
        _follow = true;
        _followSince = DateTime.UtcNow;
        _route = [];
        if (CursorNow() is { } now) { _at = now; _placed = true; }
        Keep(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// The step is over: the label stops following. A control pressed without the mouse (through the app's accessibility interface)
    /// gets a pulse where it was pressed, at once; a step the real mouse did has nothing to replay.
    /// </summary>
    public void Finished(IReadOnlyList<(int X, int Y)> points, bool usedTheMouse)
    {
        if (!OperatingSystem.IsWindows()) return;
        _follow = false;
        if (!usedTheMouse && points.Count > 0)
        {
            _at = (points[^1].X, points[^1].Y);
            _placed = true;
            _pulseAt = DateTime.UtcNow;
        }
        Keep(TimeSpan.FromSeconds(1.2));
    }

    private static (double X, double Y)? CursorNow() => GetCursorPos(out var point) ? (point.X, point.Y) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    /// <summary>How long the pointer takes over a route: a quick glide to a click, a short replay of a drawing.</summary>
    public static TimeSpan RouteLength(int points) => points <= 1
        ? TimeSpan.FromMilliseconds(320)
        : TimeSpan.FromMilliseconds(Math.Clamp(points * 14, 400, 1600));

    /// <summary>A point along the route, <paramref name="done"/> from 0 to 1, eased at both ends.</summary>
    public static (double X, double Y) Along(IReadOnlyList<(double X, double Y)> route, double done)
    {
        if (route.Count == 0) return (0, 0);
        if (route.Count == 1) return route[0];
        done = Math.Clamp(done, 0, 1);
        var eased = done < 0.5 ? 2 * done * done : 1 - Math.Pow(-2 * done + 2, 2) / 2;
        var place = eased * (route.Count - 1);
        var index = Math.Min((int)place, route.Count - 2);
        var part = place - index;
        return (route[index].X + (route[index + 1].X - route[index].X) * part, route[index].Y + (route[index + 1].Y - route[index].Y) * part);
    }

    private void Keep(TimeSpan forHowLong)
    {
        var until = DateTime.UtcNow + forHowLong;
        if (until > _until) _until = until;
        if (!_placed && Screens?.Primary is { } screen)
        {
            _at = (screen.WorkingArea.Center.X, screen.WorkingArea.Center.Y);
            _placed = true;
        }
        if (!IsVisible) Show();
        Place();
        _tick.Start();
    }

    private void Step()
    {
        var now = DateTime.UtcNow;
        if (now > _until)
        {
            _tick.Stop();
            Hide();
            return;
        }
        // A step that never reported back (stopped halfway) doesn't keep the label on the pointer.
        if (_follow && now - _followSince > TimeSpan.FromMinutes(2)) _follow = false;
        if (_working) _until = now + TimeSpan.FromSeconds(1.5);
        if (_follow)
        {
            if (CursorNow() is { } live) _at = live;
            _until = now + TimeSpan.FromSeconds(1);
        }
        else if (_route.Count > 0)
        {
            var done = _routeLength.TotalMilliseconds <= 0 ? 1 : (now - _routeStart).TotalMilliseconds / _routeLength.TotalMilliseconds;
            _at = Along(_route, done);
            if (done >= 1) _route = [];
        }
        var sincePulse = (now - _pulseAt).TotalMilliseconds;
        _pulse.Opacity = sincePulse is >= 0 and < 450 ? 1 - sincePulse / 450 : 0;
        var grow = sincePulse is >= 0 and < 450 ? 1 + sincePulse / 450 : 1;
        _pulse.RenderTransform = new ScaleTransform(grow, grow);
        Place();
    }

    private void Place()
    {
        var scaling = Screens?.ScreenFromPoint(new PixelPoint((int)_at.X, (int)_at.Y))?.Scaling ?? 1;
        var half = (int)(Size * scaling / 2);
        Position = new PixelPoint((int)_at.X - half, (int)_at.Y - half);
    }

    private void MakeClickThrough()
    {
        if (!OperatingSystem.IsWindows() || TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero) return;
        const int ExStyle = -20;
        const long Transparent = 0x20, Layered = 0x80000, NoActivate = 0x08000000, ToolWindow = 0x80;
        var style = GetWindowLongPtr(handle, ExStyle).ToInt64();
        SetWindowLongPtr(handle, ExStyle, new IntPtr(style | Transparent | Layered | NoActivate | ToolWindow));
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        base.OnClosed(e);
    }

    /// <summary>What a tool does, in a few words: Egyptian Arabic when the person speaks Arabic, else English.</summary>
    public static string Caption(string tool, string detail, bool arabic = false)
    {
        detail = detail.Trim();
        if (detail.Length > 40) detail = detail[..40] + "…";
        string With(string words) => detail.Length > 0 ? words + " " + detail : words;
        return arabic
            ? tool switch
            {
                "draw_strokes" => "بيرسم",
                "mouse_click" or "click_control" => With("بيدوس على"),
                "set_control" => With("بيظبط"),
                "mouse_drag" => "بيسحب",
                "scroll" => "بيعمل سكرول",
                "press_keys" => With("بيدوس"),
                "type_text" => "بيكتب",
                "open_app" => With("بيفتح"),
                "open_url" => With("بيفتح"),
                "open_folder" => With("بيفتح فولدر"),
                "close_app" => With("بيقفل"),
                "focus_app" => With("بيجيب"),
                "window_size" => "بيظبط حجم الشباك",
                "read_screen_text" => "بيقرا اللي على الشاشة",
                "screen_state" or "window_controls" => "بيبص على الشاشة",
                "whatsapp_draft" => With("بيكتب رسالة لـ"),
                "form_fields" => "بيقرا الفورم",
                "fill_form" => "بيملا الفورم",
                "video_trim" => "بيقص الفيديو",
                "picture_edit" => "بيعدّل الصورة",
                "run_command" => "بيشغّل أمر",
                "write_file" => "بيكتب الملف",
                "read_file" => "بيقرا الملف",
                _ => "Spino شغال",
            }
            : tool switch
            {
                "draw_strokes" => "Drawing",
                "mouse_click" or "click_control" => With("Pressing"),
                "set_control" => With("Setting"),
                "mouse_drag" => "Dragging",
                "scroll" => "Scrolling",
                "press_keys" => With("Pressing"),
                "type_text" => "Typing",
                "open_app" or "open_url" => With("Opening"),
                "open_folder" => With("Opening folder"),
                "close_app" => With("Closing"),
                "focus_app" => With("Bringing up"),
                "window_size" => "Resizing the window",
                "read_screen_text" => "Reading the screen",
                "screen_state" or "window_controls" => "Looking at the screen",
                "whatsapp_draft" => With("Writing to"),
                "form_fields" => "Reading the form",
                "fill_form" => "Filling the form",
                "video_trim" => "Cutting the video",
                "picture_edit" => "Editing the picture",
                "run_command" => "Running a command",
                "write_file" => "Writing the file",
                "read_file" => "Reading the file",
                _ => "Spino is working",
            };
    }

    /// <summary>Every step on the computer shows the pointer and what it does; only bookkeeping (tasks, contacts, routines, guides) doesn't.</summary>
    public static bool ShowsFor(string tool) => !(tool.StartsWith("planner_", StringComparison.Ordinal) || tool.StartsWith("contact_", StringComparison.Ordinal)
        || tool.StartsWith("routine_", StringComparison.Ordinal) || tool.StartsWith("app_guide", StringComparison.Ordinal) || tool.StartsWith("project_", StringComparison.Ordinal)
        || tool is "spino_identity" or "trex_handoff" or "remember" or "recall" or "forget");

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
}
