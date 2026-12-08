using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

/// <summary>
/// The small running dinosaur that says a request is still working. Four frames drawn as blocks, so it reads as a sprite
/// rather than an illustration, and it keeps moving for as long as work is happening. It is the signal that something is
/// running, so it stops and hides the moment nothing is: no animation, no dinosaur.
/// </summary>
public sealed class DinoSprite : Control
{
    /// <summary>How fast the sprite steps. Fast enough to read as running at a glance, slow enough not to flicker.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(160);

    /// <summary>One character per block: X is the dinosaur, a dot is empty. Every frame is the same size.</summary>
    internal static IReadOnlyList<string[]> FrameRows => Frames;

    private static readonly string[][] Frames =
    [
        [
            ".........XXXX.",
            "........XXXXXX",
            "........XX.XXX",
            "........XXXXXX",
            "........XXXX..",
            "X.......XXXXX.",
            "XX.....XXXXXX.",
            "XXX...XXXXXXX.",
            "XXXX.XXXXXXXX.",
            "XXXXXXXXXXXXX.",
            ".XXXXXXXXXXX..",
            "..XXX...XXX...",
            "..XX.....XX...",
            "..X.......X...",
        ],
        [
            ".........XXXX.",
            "........XXXXXX",
            "........XX.XXX",
            "........XXXXXX",
            "........XXXX..",
            "X.......XXXXX.",
            "XX.....XXXXXX.",
            "XXX...XXXXXXX.",
            "XXXX.XXXXXXXX.",
            "XXXXXXXXXXXXX.",
            ".XXXXXXXXXXX..",
            "...XXX..XXX...",
            "...XX....XX...",
            "...X......X...",
        ],
        [
            ".........XXXX.",
            "........XXXXXX",
            "........XX.XXX",
            "........XXXXXX",
            "........XXXX..",
            "XX......XXXXX.",
            "XXX....XXXXXX.",
            "XXX...XXXXXXX.",
            "XXXX.XXXXXXXX.",
            "XXXXXXXXXXXXX.",
            ".XXXXXXXXXXX..",
            "..XXX...XXX...",
            "..XXX...XXX...",
            "..XXX...XXX...",
        ],
        [
            ".........XXXX.",
            "........XXXXXX",
            "........XX.XXX",
            "........XXXXXX",
            "........XXXX..",
            "XX......XXXXX.",
            "XXX....XXXXXX.",
            "XXX...XXXXXXX.",
            "XXXX.XXXXXXXX.",
            "XXXXXXXXXXXXX.",
            ".XXXXXXXXXXX..",
            "....XXX.XXX...",
            "....XX...XX...",
            "....X.....X...",
        ],
    ];

    private readonly DispatcherTimer _timer = new() { Interval = Step };
    private int _frame;
    private bool _running;

    public DinoSprite()
    {
        Width = 21;
        Height = 21;
        IsVisible = false;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        AutomationProperties.SetName(this, "Working");
        _timer.Tick += (_, _) => Advance();
    }

    /// <summary>Which frame is showing. Exposed so the acceptance check can prove it moves without a window.</summary>
    public int Frame => _frame;

    /// <summary>How many frames the run cycles through.</summary>
    internal static int FrameCount => Frames.Length;

    /// <summary>
    /// Steps to the next frame. The timer calls this on every beat, and the acceptance check calls it directly so the
    /// movement can be proved without waiting on a window.
    /// </summary>
    internal void Advance()
    {
        if (!_running) return;
        _frame = (_frame + 1) % Frames.Length;
        InvalidateVisual();
    }

    /// <summary>Whether the sprite is stepping right now: true for exactly as long as work is happening.</summary>
    public bool Running
    {
        get => _running;
        set
        {
            if (_running == value) return;
            _running = value;
            if (value) { if (!_timer.IsEnabled) _timer.Start(); }
            else { _timer.Stop(); _frame = 0; InvalidateVisual(); }
        }
    }

    /// <summary>One block of the sprite, in pixels. Fixed, so the dinosaur is the same size and shape everywhere.</summary>
    private const double Pixel = 1.5;

    public override void Render(DrawingContext context)
    {
        var brush = new SolidColorBrush(Color.Parse("#5CCB93"));
        var frame = Frames[_frame % Frames.Length];
        for (var row = 0; row < frame.Length; row++)
        for (var column = 0; column < frame[row].Length; column++)
        {
            if (frame[row][column] != 'X') continue;
            context.FillRectangle(brush, new Rect(column * Pixel, row * Pixel, Pixel, Pixel));
        }
    }

}
