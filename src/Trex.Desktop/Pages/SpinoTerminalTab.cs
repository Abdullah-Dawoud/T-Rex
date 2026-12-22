using Avalonia.Controls;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>Spino's commands in the side panel's Terminal: what it runs and what comes out, live. It never opens by itself.</summary>
public sealed class SpinoTerminalTab : UserControl
{
    private readonly SpinoTerminalLog _log;
    private readonly TextBlock _output = Kit.Selectable("", "mono");
    private readonly TextBlock _status = Kit.Text("", "caption");
    private readonly Button _stop;
    private readonly FollowScrollView _follow;
    private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(80) };

    public SpinoTerminalTab(SpinoTerminalLog log, Action stop)
    {
        _log = log;
        _output.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _status.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        _stop = Kit.Button("Stop", stop, "subtle", Icons.Stop);
        var bar = Kit.Row(8, _status, _stop, Kit.Button("Clear", log.Clear, "subtle"));
        bar.Margin = new Avalonia.Thickness(12, 6, 12, 0);
        DockPanel.SetDock(bar, Dock.Top);
        _follow = new FollowScrollView(new ScrollViewer { Padding = new Avalonia.Thickness(12, 8), Content = _output });
        Content = new DockPanel { Children = { bar, _follow } };
        // Output can come many times a second: it is drawn a few times a second, and only while someone looks.
        _soon.Tick += (_, _) => { _soon.Stop(); Draw(); };
        void Changed() => Dispatcher.UIThread.Post(() => { if (!_soon.IsEnabled) _soon.Start(); });
        AttachedToVisualTree += (_, _) => { _log.Changed += Changed; Draw(); };
        DetachedFromVisualTree += (_, _) => { _log.Changed -= Changed; _soon.Stop(); };
    }

    private void Draw()
    {
        var running = _log.Running;
        _status.Text = running == 0 ? "Spino's commands" : running == 1 ? "Running" : running + " running";
        _stop.IsVisible = running > 0;
        _output.Text = _log.Text;
        _follow.ContentChanged();
    }
}
