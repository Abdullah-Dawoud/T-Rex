using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>
/// A small pixel T-Rex that runs along a short track while an agent works. It is the "still alive" signal under the live
/// activity: a person glancing at the window sees it moving and knows the run has not stopped. Drawn from rectangles, two
/// leg frames and a little bob, so it costs nothing to render. With motion turned off it stands still.
/// </summary>
internal sealed class RunningDino : Canvas
{
    /// <summary>One pixel of the sprite, in device-independent pixels.</summary>
    private const double Pixel = 2;
    /// <summary>How far the dino runs before it turns around.</summary>
    private const double Track = 96;

    // The body without legs, 12 x 9 pixels, facing right. 1 is filled.
    private static readonly string[] Body =
    [
        "......xxxxx.",
        "......x.xxxx",
        "......xxxxxx",
        "......xxx...",
        "x....xxxxx..",
        "xx..xxxxxx..",
        "xxxxxxxxx...",
        ".xxxxxxxx...",
        "..xxxxxx....",
    ];
    private static readonly string[][] Legs =
    [
        ["...x..x.....", "...x...x...."],
        ["....xx......", "....x.x....."],
    ];

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly Canvas _sprite = new();
    private readonly Canvas[] _legFrames;
    private readonly ScaleTransform _flip = new(1, 1);
    private double _x;
    private int _direction = 1, _frame;
    private bool _running;

    public RunningDino()
    {
        Width = Track + Body[0].Length * Pixel;
        Height = (Body.Length + 2) * Pixel + 2;
        ClipToBounds = true;
        IsHitTestVisible = false;
        DrawRows(_sprite, Body, 0);
        _legFrames = Legs.Select(frame => { var canvas = new Canvas(); DrawRows(canvas, frame, Body.Length); return canvas; }).ToArray();
        foreach (var legs in _legFrames) _sprite.Children.Add(legs);
        _sprite.Width = Body[0].Length * Pixel;
        _sprite.Height = (Body.Length + 2) * Pixel;
        _sprite.RenderTransformOrigin = RelativePoint.Center;
        _sprite.RenderTransform = _flip;
        Children.Add(_sprite);
        ShowFrame(0);
        _timer.Tick += (_, _) => Step();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        AttachedToVisualTree += (_, _) => { if (_running) Start(); };
    }

    /// <summary>Whether the dino is running. Off hides nothing; the owner decides visibility.</summary>
    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            if (value) Start(); else _timer.Stop();
        }
    }

    private void Start()
    {
        if (!MotionPreference.Enabled) { _timer.Stop(); return; }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Step()
    {
        _x += _direction * 3;
        if (_x >= Track) { _x = Track; _direction = -1; }
        else if (_x <= 0) { _x = 0; _direction = 1; }
        _flip.ScaleX = _direction;
        _frame = (_frame + 1) % _legFrames.Length;
        ShowFrame(_frame);
        SetLeft(_sprite, _x);
        // A small bob on every other step reads as running rather than sliding.
        SetTop(_sprite, _frame == 0 ? 0 : 1);
    }

    private void ShowFrame(int frame)
    {
        for (var index = 0; index < _legFrames.Length; index++) _legFrames[index].IsVisible = index == frame;
    }

    private static void DrawRows(Canvas canvas, string[] rows, int top)
    {
        for (var row = 0; row < rows.Length; row++)
            for (var column = 0; column < rows[row].Length; column++)
            {
                if (rows[row][column] != 'x') continue;
                var cell = new Rectangle { Width = Pixel, Height = Pixel };
                cell.Res(Shape.FillProperty, "AccentBrush");
                SetLeft(cell, column * Pixel);
                SetTop(cell, (top + row) * Pixel);
                canvas.Children.Add(cell);
            }
    }
}
