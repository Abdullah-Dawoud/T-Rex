using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>Shares one clock among the active text labels on a surface.</summary>
internal sealed class TextShimmer
{
    private readonly Control _owner;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _elapsed = new();
    private readonly Dictionary<TextBlock, (string Resource, LinearGradientBrush Brush)> _labels = [];
    private bool _attached;

    public TextShimmer(Control owner)
    {
        _owner = owner;
        _timer.Tick += (_, _) => Tick();
        owner.AttachedToVisualTree += (_, _) => _attached = true;
        owner.DetachedFromVisualTree += (_, _) => { _attached = false; Clear(); };
        owner.ActualThemeVariantChanged += (_, _) => Clear();
    }

    public bool CanAnimate => _attached && _owner.ActualThemeVariant != App.HighContrast && MotionEnabled;

    public void Update(IEnumerable<(TextBlock Label, string Resource)> labels)
    {
        if (!CanAnimate) { Clear(); return; }
        var desired = labels.ToDictionary(item => item.Label, item => item.Resource);
        foreach (var (label, active) in _labels.ToArray())
        {
            if (desired.TryGetValue(label, out var resource) && active.Resource == resource) continue;
            label.Res(TextBlock.ForegroundProperty, active.Resource);
            _labels.Remove(label);
        }
        foreach (var (label, resource) in desired)
        {
            if (_labels.ContainsKey(label) || !_owner.TryFindResource(resource, out var baseBrush) || baseBrush is not ISolidColorBrush normal
                || !_owner.TryFindResource("AccentBrush", out var accentBrush) || accentBrush is not ISolidColorBrush accent) continue;
            static byte Mix(byte a, byte b) => (byte)((a + b * 2) / 3);
            var highlight = Color.FromRgb(Mix(normal.Color.R, accent.Color.R), Mix(normal.Color.G, accent.Color.G), Mix(normal.Color.B, accent.Color.B));
            var brush = new LinearGradientBrush { GradientStops = new GradientStops
            {
                new GradientStop(normal.Color, 0), new GradientStop(normal.Color, .5), new GradientStop(highlight, .58),
                new GradientStop(normal.Color, .66), new GradientStop(normal.Color, 1),
            } };
            label.Foreground = brush;
            _labels.Add(label, (resource, brush));
        }
        if (_labels.Count == 0) { Clear(); return; }
        if (!_timer.IsEnabled) { _elapsed.Restart(); _timer.Start(); }
        Tick();
    }

    public void Clear()
    {
        _timer.Stop();
        _elapsed.Reset();
        foreach (var (label, active) in _labels) label.Res(TextBlock.ForegroundProperty, active.Resource);
        _labels.Clear();
    }

    private void Tick()
    {
        var phase = _elapsed.Elapsed.TotalSeconds % 2.4 / 2.4;
        foreach (var (label, active) in _labels)
        {
            var position = phase * 1.4 - .7;
            if (IsRightToLeft(label.Text)) position = -position;
            active.Brush.StartPoint = new RelativePoint(position, 0, RelativeUnit.Relative);
            active.Brush.EndPoint = new RelativePoint(position + 1, 0, RelativeUnit.Relative);
        }
    }

    internal static bool IsRightToLeft(string? text)
    {
        foreach (var letter in text ?? "")
            if (char.IsLetter(letter)) return letter is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC';
        return false;
    }

    internal static bool MotionEnabled => OperatingSystem.IsWindows() && SystemParametersInfoW(0x1042, 0, out var enabled, 0) && enabled != 0;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
