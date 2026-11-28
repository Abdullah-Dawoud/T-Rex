using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Trex.Desktop.Ui;

/// <summary>Follows appended content until the reader deliberately leaves the end. Never takes keyboard focus.</summary>
public sealed class FollowScrollView : Grid
{
    public ScrollViewer Scroll { get; }
    public Button JumpToLatestButton { get; }
    public bool IsFollowing { get; private set; } = true;
    private bool _pending;
    private bool _moving;
    private double _readingOffset;
    private double? _appliedOffset;
    private readonly DispatcherTimer? _followMotion;
    private bool _snapToLatest = true;

    public FollowScrollView(ScrollViewer scroll, bool hostScroll = true, bool animateAppends = false)
    {
        Scroll = scroll;
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        if (hostScroll) Children.Add(scroll);
        JumpToLatestButton = Kit.Button("", JumpToLatest, "subtle", tooltip: "Jump to latest");
        JumpToLatestButton.Content = Kit.Icon(Icons.ChevronDown, 16);
        JumpToLatestButton.Width = 32; JumpToLatestButton.Height = 32; JumpToLatestButton.Padding = new Thickness(0);
        JumpToLatestButton.CornerRadius = new CornerRadius(16);
        Avalonia.Automation.AutomationProperties.SetName(JumpToLatestButton, "Jump to latest");
        JumpToLatestButton.Opacity = .85;
        JumpToLatestButton.HorizontalAlignment = HorizontalAlignment.Right;
        JumpToLatestButton.VerticalAlignment = VerticalAlignment.Bottom;
        JumpToLatestButton.Margin = new Thickness(12, 12, 20, 12);
        JumpToLatestButton.IsVisible = false;
        Children.Add(JumpToLatestButton);
        if (animateAppends)
        {
            _followMotion = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _followMotion.Tick += (_, _) =>
            {
                var bottom = Bottom;
                if (_appliedOffset is { } applied && Math.Abs(Math.Min(applied, bottom) - Scroll.Offset.Y) > .1)
                {
                    _followMotion.Stop();
                    return; // Let ScrollChanged record the reader's new position before following again.
                }
                var gap = bottom - Scroll.Offset.Y;
                if (Math.Abs(gap) <= 1 || !IsFollowing) _followMotion.Stop();
                if (IsFollowing) SetOffset(_followMotion.IsEnabled ? Scroll.Offset.Y + .45 * gap : bottom);
            };
        }
        scroll.ScrollChanged += (_, change) =>
        {
            if (_moving) return;
            var extentChanged = Math.Abs(change.ExtentDelta.Y) > .1 || Math.Abs(change.ViewportDelta.Y) > .1;
            // A virtualized list can change its measured extent in the same notification as an
            // upward user scroll. Do not let that extent correction overwrite reading intent.
            if (Math.Abs(change.OffsetDelta.Y) > .1 && (_appliedOffset is not { } applied || Math.Abs(applied - scroll.Offset.Y) > .1))
            {
                _followMotion?.Stop();
                IsFollowing = Bottom - scroll.Offset.Y <= 48;
                _readingOffset = scroll.Offset.Y;
                JumpToLatestButton.IsVisible = !IsFollowing;
            }
            if (extentChanged) ContentChanged();
        };
        AttachedToVisualTree += (_, _) => ContentChanged();
        DetachedFromVisualTree += (_, _) => _followMotion?.Stop();
    }

    public void JumpToLatest()
    {
        IsFollowing = true;
        _snapToLatest = true;
        JumpToLatestButton.IsVisible = false;
        ContentChanged();
    }

    public void Reset() { _readingOffset = 0; JumpToLatest(); }

    public void ContentChanged()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pending = false;
            if (!IsAttachedToVisualTree()) return;
            var canAnimate = _followMotion is not null && TextShimmer.MotionEnabled;
            if (IsFollowing && !_snapToLatest && canAnimate && Bottom - Scroll.Offset.Y > 1)
            {
                _followMotion!.Start();
                return;
            }
            _followMotion?.Stop();
            _snapToLatest = false;
            SetOffset(IsFollowing ? Bottom : Math.Min(_readingOffset, Bottom));
        }, DispatcherPriority.Background);
    }

    private double Bottom => Math.Max(0, Scroll.Extent.Height - Scroll.Viewport.Height);

    private void SetOffset(double offset)
    {
        _appliedOffset = offset;
        _moving = true;
        try { Scroll.Offset = new Vector(0, offset); }
        finally { _moving = false; }
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;
}
