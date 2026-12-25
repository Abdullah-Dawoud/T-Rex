using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Spino;

/// <summary>
/// Where Spino's own pointer is and what it is doing, as a function of time. The pointer belongs to Spino: it knows nothing about the
/// person's mouse. It stays where Spino last acted, glides to where the next step acts (from the step's own arguments when they say so,
/// else from its answer), moves along a drawing, pulses on a press, and is hidden while a step has no place on the screen.
/// </summary>
internal sealed class SpinoPointer
{
    public static readonly TimeSpan Glide = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan Pulse = TimeSpan.FromMilliseconds(420);
    /// <summary>How long it stays after the work ended, and how long it then takes to fade.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(1), Fade = TimeSpan.FromMilliseconds(220);
    /// <summary>The steps that work at a place on the screen; every other one (reading, commands, opening) shows only its caption.</summary>
    private static readonly HashSet<string> Hands = new(StringComparer.Ordinal)
        { "mouse_click", "mouse_drag", "click_control", "set_control", "draw_strokes", "draw_picture", "scroll", "type_text" };

    private (double X, double Y) _from, _target;
    private IReadOnlyList<(double X, double Y)> _path = [];
    private DateTime _start = DateTime.MinValue, _pulseAt = DateTime.MaxValue, _until = DateTime.MinValue;
    private bool _placed, _working, _presses, _went;

    /// <summary>True when Spino has a place on the screen and the step (or the pause after it) is about it.</summary>
    public bool Shown { get; private set; }

    /// <summary>The last place Spino acted at, null until it has acted somewhere.</summary>
    public (double X, double Y)? Place => _placed ? _target : null;

    /// <summary>The places a step's arguments already hold: a point (x, y), or the two ends of a drag.</summary>
    public static IReadOnlyList<(double X, double Y)> Places(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object) return [];
        if (arguments.TryGetProperty("in_picture", out var pictured) && pictured.ValueKind == JsonValueKind.True) return []; // a place in a picture: the answer says where on the screen
        double? Number(string name) => !arguments.TryGetProperty(name, out var value) ? null
            : value.ValueKind == JsonValueKind.Number ? value.GetDouble()
            : value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
        if (Number("x") is { } x && Number("y") is { } y) return [(x, y)];
        return Number("from_x") is { } fromX && Number("from_y") is { } fromY && Number("to_x") is { } toX && Number("to_y") is { } toY ? [(fromX, fromY), (toX, toY)] : [];
    }

    /// <summary>A step begins: the pointer goes where the step's arguments say, stays where it is when only the answer will tell, or hides.</summary>
    public void Start(string tool, IReadOnlyList<(double X, double Y)> places, DateTime now)
    {
        _presses = tool is "mouse_click" or "click_control" or "set_control";
        _went = places.Count > 0;
        if (_went) Go(places, _presses, now);
        else Shown = _placed && Hands.Contains(tool);
        Keep(now);
    }

    /// <summary>A step is over: the pointer goes where it acted, unless it is already there (or on its way).</summary>
    public void Finish(IReadOnlyList<(int X, int Y)> points, DateTime now)
    {
        if (points.Count > 0)
        {
            (double X, double Y) last = (points[^1].X, points[^1].Y);
            if (!_went || _target != last) Go(points.Select(point => ((double)point.X, (double)point.Y)).ToList(), _presses || points.Count == 1, now);
        }
        _went = false;
        Keep(now);
    }

    /// <summary>While Spino works on a request the pointer stays between steps; false lets it fade a moment later.</summary>
    public void Working(bool working, DateTime now)
    {
        if (_working && !working) _until = Later(now, Arrival) + Linger;
        _working = working;
        if (working) Keep(now);
    }

    private void Go(IReadOnlyList<(double X, double Y)> places, bool press, DateTime now)
    {
        _from = _placed ? At(now) : places[0];   // the first place is where it appears, not somewhere it comes from
        _path = places;
        _target = places[^1];
        _start = _placed && Shown ? now : now - Glide;   // out of sight it doesn't travel: it is simply there
        _placed = true;
        Shown = true;
        _pulseAt = press ? Arrival : DateTime.MaxValue;
    }

    private void Keep(DateTime now) => _until = Later(now, Arrival) + Linger;

    private DateTime Arrival => _start == DateTime.MinValue ? _start : _start + Glide + PathLength(_path.Count);

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    /// <summary>How long the pointer takes along a step's own path: none for a click, short for a drag, a brisk run for a drawing.</summary>
    public static TimeSpan PathLength(int points) => points <= 1 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Clamp(points * 8, 220, 900));

    /// <summary>Where the pointer is at <paramref name="now"/>, in screen pixels.</summary>
    public (double X, double Y) At(DateTime now)
    {
        if (_path.Count == 0) return _target;
        var gone = now - _start;
        if (gone < Glide) return Along([_from, _path[0]], gone / Glide, ease: true);
        var length = PathLength(_path.Count);
        return length == TimeSpan.Zero ? _target : Along(_path, (gone - Glide) / length, ease: false);
    }

    /// <summary>A point along the route, <paramref name="done"/> from 0 to 1.</summary>
    public static (double X, double Y) Along(IReadOnlyList<(double X, double Y)> route, double done, bool ease)
    {
        if (route.Count == 0) return (0, 0);
        done = Math.Clamp(done, 0, 1);
        if (route.Count == 1 || done >= 1) return route[^1];
        if (ease) done = 1 - Math.Pow(1 - done, 3);   // off at once, gently in
        var place = done * (route.Count - 1);
        var index = Math.Min((int)place, route.Count - 2);
        var part = place - index;
        return (route[index].X + (route[index + 1].X - route[index].X) * part, route[index].Y + (route[index + 1].Y - route[index].Y) * part);
    }

    /// <summary>How far a press's ring has grown, 0 to 1; null when there is none.</summary>
    public double? PulseAt(DateTime now) => _pulseAt != DateTime.MaxValue && now >= _pulseAt && now - _pulseAt < Pulse ? (now - _pulseAt) / Pulse : null;

    /// <summary>1 while Spino works, then down to 0 as it fades.</summary>
    public double Opacity(DateTime now) => _working || now <= _until ? 1 : Math.Max(0, 1 - (now - _until) / Fade);
}

/// <summary>
/// Spino's own pointer on the screen: an orange arrow with a "Spino" tag, separate from the person's mouse, so it looks like a second
/// person working on the same computer, with a line saying what it is doing ("بيرسم"). A step with no place on the screen shows only
/// that line, small, at the lower edge of the screen Spino is working on. It can't be clicked: clicks go through it to the app
/// underneath. Windows only.
/// </summary>
public sealed class SpinoOverlay : SpinoFloatingWindow
{
    // The window in its own units, and where in it the arrow's tip is.
    private const int WindowWidth = 360, WindowHeight = 200, TipX = 180, TipY = 100;
    /// <summary>Spino's colour, unlike any system pointer, so the two are never confused.</summary>
    public static readonly Color PointerColor = Color.Parse("#FF7A3D");
    private readonly TextBlock _caption;
    private readonly Border _pulse, _label;
    private readonly Control _arrow, _tag, _dot;
    private readonly ScaleTransform _pulseScale = new(1, 1);
    private readonly DispatcherTimer _tick;
    private readonly SpinoPointer _pointer = new();
    private (int X, int Y, double Scaling) _at = (int.MinValue, 0, 0);

    public SpinoOverlay()
    {
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Width = WindowWidth;
        Height = WindowHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        IsHitTestVisible = false;
        var color = new SolidColorBrush(PointerColor);
        T At<T>(T control, double left, double top) where T : Control
        {
            control.HorizontalAlignment = HorizontalAlignment.Left;
            control.VerticalAlignment = VerticalAlignment.Top;
            control.Margin = new Thickness(left, top, 0, 0);
            return control;
        }
        // The arrow's tip is the point Spino acts on.
        _arrow = At(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,22 L6,16.5 L10.5,26 L14.5,24 L10,15 L17.5,15 Z"),
            Fill = color, Stroke = Brushes.White, StrokeThickness = 1.6, StrokeJoin = PenLineJoin.Round,
            Effect = new DropShadowEffect { BlurRadius = 6, OffsetX = 0, OffsetY = 1, Color = Color.Parse("#66000000") },
        }, TipX, TipY);
        _tag = At(new Border
        {
            Background = color, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1),
            Child = new TextBlock { Text = "Spino", FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Brushes.White },
        }, TipX + 16, TipY + 20);
        _pulse = At(new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(3), BorderBrush = color, Opacity = 0, RenderTransform = _pulseScale,
        }, TipX - 17, TipY - 17);
        _caption = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
        _dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center };
        _label = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E6111520")), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { _dot, _caption } },
        };
        Content = new Grid { Children = { _pulse, _arrow, _tag, _label } };
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => Step());
        _tick.Stop();
        Opened += (_, _) => MakeClickThrough();
        // Another screen's scaling redraws the window at another size: the tip goes back to its point at once.
        ScalingChanged += (_, _) => { _at.X = int.MinValue; Dispatcher.UIThread.Post(() => { if (IsVisible) Step(); }); };
    }

    /// <summary>A step begins: what it is, and the places its arguments already name (<see cref="SpinoPointer.Places"/>).</summary>
    public void Begin(string tool, string caption, IReadOnlyList<(double X, double Y)> places)
    {
        if (!OperatingSystem.IsWindows()) return;
        _caption.Text = caption;
        _caption.FlowDirection = caption.Any(c => c is >= '\u0600' and <= '\u06FF') ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _pointer.Start(tool, places, DateTime.UtcNow);
        _pointer.Working(true, DateTime.UtcNow);
        Appear();
    }

    /// <summary>The step is over, with the points it acted at (none for one that has no place).</summary>
    public void Finished(IReadOnlyList<(int X, int Y)> points)
    {
        if (!OperatingSystem.IsWindows() || !IsVisible && points.Count == 0) return;
        _pointer.Finish(points, DateTime.UtcNow);
        Appear();
    }

    /// <summary>The request is done: the pointer fades a moment later.</summary>
    public void WorkEnded() => _pointer.Working(false, DateTime.UtcNow);

    /// <summary>The person ended everything: the pointer is gone at once.</summary>
    public void Vanish()
    {
        _pointer.Working(false, DateTime.UtcNow);
        _tick.Stop();
        Hide();
    }

    private void Appear()
    {
        Step();   // in its place before it shows, so it never flashes where it was last time
        if (!IsVisible) { Show(); _at.X = int.MinValue; Step(); }
        _tick.Start();
    }

    private void Step()
    {
        var now = DateTime.UtcNow;
        var opacity = _pointer.Opacity(now);
        if (opacity <= 0)
        {
            _tick.Stop();
            Hide();
            return;
        }
        ((Control)Content!).Opacity = opacity;
        var pulse = _pointer.PulseAt(now);
        _pulse.Opacity = 1 - (pulse ?? 1);
        _pulseScale.ScaleX = _pulseScale.ScaleY = 1 + (pulse ?? 0);
        var shown = _pointer.Shown;
        _arrow.IsVisible = _tag.IsVisible = shown;
        _dot.IsVisible = !shown;
        if (shown)
        {
            var (x, y) = _pointer.At(now);
            var point = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
            var screen = Screens?.ScreenFromPoint(point);
            // Under the pointer, or above it where the screen ends.
            var below = screen is null || point.Y + 80 * screen.Scaling <= screen.WorkingArea.Bottom;
            _label.Margin = new Thickness(0, below ? TipY + 44 : TipY - 34, 0, 0);
            MoveTo(point, screen?.Scaling ?? 1);
        }
        else if (WorkScreen() is { } screen)
        {
            _label.Margin = new Thickness(0, TipY, 0, 0);
            MoveTo(new PixelPoint(screen.WorkingArea.Center.X, screen.WorkingArea.Bottom - (int)(44 * screen.Scaling)), screen.Scaling);
        }
    }

    /// <summary>The screen Spino is working on: where it last acted, else the one with the window in front.</summary>
    private Avalonia.Platform.Screen? WorkScreen()
    {
        if (_pointer.Place is { } place && Screens?.ScreenFromPoint(new PixelPoint((int)place.X, (int)place.Y)) is { } last) return last;
        if (GetForegroundWindow() is var front && front != IntPtr.Zero && GetWindowRect(front, out var box)
            && Screens?.ScreenFromPoint(new PixelPoint((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2)) is { } screen) return screen;
        return Screens?.Primary;
    }

    /// <summary>The window's box, in screen pixels, that puts the arrow's tip on <paramref name="point"/> when it is drawn at <paramref name="scaling"/>.</summary>
    internal static PixelRect Box(PixelPoint point, double scaling) => new(
        point.X - (int)Math.Round(TipX * scaling), point.Y - (int)Math.Round(TipY * scaling),
        (int)Math.Round(WindowWidth * scaling), (int)Math.Round(WindowHeight * scaling));

    /// <summary>
    /// Puts the tip on a screen pixel. Moving to a screen with another scaling makes Windows redraw the window at that scaling during the
    /// move, so the box is worked out again with the scaling the window then really has: the tip is on its point on every screen.
    /// </summary>
    private void MoveTo(PixelPoint point, double scaling)
    {
        if (_at == (point.X, point.Y, RenderScaling)) return;
        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero)
        {
            Position = Box(point, scaling).Position;
            return;
        }
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var drawn = RenderScaling;
            var box = Box(point, drawn);
            const uint NoActivate = 0x10, NoZOrder = 0x4, NoOwnerZOrder = 0x200;
            SetWindowPos(handle, IntPtr.Zero, box.X, box.Y, box.Width, box.Height, NoActivate | NoZOrder | NoOwnerZOrder);
            if (RenderScaling == drawn) break;
        }
        _at = (point.X, point.Y, RenderScaling);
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
                "draw_strokes" or "draw_picture" => "بيرسم",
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
                "whatsapp_read" => With("بيقرا شات"),
                "form_fields" => "بيقرا الفورم",
                "fill_form" => "بيملا الفورم",
                "video_trim" => "بيقص الفيديو",
                "picture_edit" => "بيعدّل الصورة",
                "run_command" => "بيشغّل أمر",
                "do_steps" => "شغال على الخطوات",
                "blender_python" => "بيبني في Blender",
                "revit_code" => "بيبني في Revit",
                "window_picture" => "بيبص على الشاشة",
                "connected_tools" or "connected_call" => With("بيستخدم"),
                "write_file" => "بيكتب الملف",
                "read_file" => "بيقرا الملف",
                _ => "Spino شغال",
            }
            : tool switch
            {
                "draw_strokes" or "draw_picture" => "Drawing",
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
                "whatsapp_read" => With("Reading the chat with"),
                "form_fields" => "Reading the form",
                "fill_form" => "Filling the form",
                "video_trim" => "Cutting the video",
                "picture_edit" => "Editing the picture",
                "run_command" => "Running a command",
                "write_file" => "Writing the file",
                "read_file" => "Reading the file",
                "revit_code" => "Building in Revit",
                "connected_tools" or "connected_call" => With("Using"),
                _ => "Spino is working",
            };
    }

    /// <summary>Every step on the computer shows the pointer and what it does; only bookkeeping (tasks, contacts, routines, guides) doesn't.</summary>
    public static bool ShowsFor(string tool) => !(tool.StartsWith("planner_", StringComparison.Ordinal) || tool.StartsWith("contact_", StringComparison.Ordinal)
        || tool.StartsWith("routine_", StringComparison.Ordinal) || tool.StartsWith("app_guide", StringComparison.Ordinal) || tool.StartsWith("project_", StringComparison.Ordinal)
        || tool is "spino_identity" or "trex_handoff" or "remember" or "recall" or "forget");

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBox { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeBox box);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
}
