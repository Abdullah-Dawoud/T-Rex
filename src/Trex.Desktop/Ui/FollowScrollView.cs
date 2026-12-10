using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    // When the reader last touched the view with the wheel, the pointer, a touch or the keyboard. Avalonia reports the ScrollViewer's
    // own corrections through the same ScrollChanged as a reader's scroll, so recency of input is the only honest attribution.
    private DateTime _readerInputAt = DateTime.MinValue;
    // One input step moves the view once. Counting them keeps a gesture's own scroll steps apart from the corrections the ScrollViewer
    // makes on its own a moment later, which arrive inside the same short window and are not the reader choosing anything.
    private int _readerSteps;
    // Which way the wheel was pushing the view. One notch can arrive as more than one scroll change - the offset the wheel asked for, then
    // another change in the same direction as the gesture finishes - and only the first of them has a step left to spend. Without the
    // direction the second one read as the ScrollViewer's own correction and the view went back to where the reader started the notch, so
    // the gesture moved nothing at all and following never came back on a platform whose wheel reports this way.
    private int _readerDirection;
    // Set when the person asked the app to show them something (the cue that says answers are waiting). That move is theirs, so the
    // view keeps it; every other move the app makes on its own is not the reader choosing a place.
    private DateTime _appScrollAt = DateTime.MinValue;
    private static readonly TimeSpan ReaderInputWindow = TimeSpan.FromMilliseconds(300);
    private static readonly Key[] ScrollKeys = [Key.Up, Key.Down, Key.PageUp, Key.PageDown, Key.Home, Key.End, Key.Space];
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
        void ReaderInput(int direction = 0) { _readerInputAt = DateTime.UtcNow; _readerSteps++; _readerDirection = direction; }
        scroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            ReaderInput(Math.Sign(e.Delta.Y));
            // The wheel is the reader's gesture, so where the view ends up after it is the reader's place even when the change arrived with no
            // step left to spend: the notch that gets the view to the end is the notch that turns following back on.
            Dispatcher.UIThread.Post(() =>
            {
                if (IsFollowing || DateTime.UtcNow - _readerInputAt >= ReaderInputWindow) return;
                if (Bottom - Scroll.Offset.Y > 48) return;
                IsFollowing = true;
                _readingOffset = Scroll.Offset.Y;
                JumpToLatestButton.IsVisible = false;
            }, DispatcherPriority.Background);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => ReaderInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerReleasedEvent, (_, _) => ReaderInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            // A drag: the scrollbar thumb, a touch pan. A pointer merely passing over the view is not the reader choosing a place.
            var point = e.GetCurrentPoint(scroll);
            if (e.Pointer.Type == PointerType.Touch || point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed) ReaderInput();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (ScrollKeys.Contains(e.Key)) ReaderInput();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        scroll.ScrollChanged += (_, change) =>
        {
            if (_moving) return;
            var extentChanged = Math.Abs(change.ExtentDelta.Y) > .1 || Math.Abs(change.ViewportDelta.Y) > .1;
            // A virtualized list can change its measured extent in the same notification as an
            // upward user scroll. Do not let that extent correction overwrite reading intent.
            // Only a change the reader made moves where they are reading. The ScrollViewer shifts the offset on its own when the
            // realised rows change height, and adopting that shift records a place the reader never chose: measured, a reader at 150
            // with an approval arriving ended up on the newest row with 2553 recorded as their position.
            if (Math.Abs(change.OffsetDelta.Y) > .1 && (_appliedOffset is not { } applied || Math.Abs(applied - scroll.Offset.Y) > .1))
            {
                // A change that carries on in the direction the wheel was pushing belongs to the same gesture, whether or not a step is left.
                var sameGesture = _readerDirection != 0 && DateTime.UtcNow - _readerInputAt < ReaderInputWindow
                    && Math.Sign(change.OffsetDelta.Y) == -_readerDirection;
                if (_readerSteps > 0 || sameGesture)
                {
                    if (_readerSteps > 0) _readerSteps--;
                    _followMotion?.Stop();
                    IsFollowing = Bottom - scroll.Offset.Y <= 48;
                    _readingOffset = scroll.Offset.Y;
                    JumpToLatestButton.IsVisible = !IsFollowing;
                }
                else if (!IsFollowing && DateTime.UtcNow - _appScrollAt > ReaderInputWindow)
                {
                    // The ScrollViewer moved the offset on its own - it does that when rows are realised and unrealised - and no input
                    // came from the reader. That is not the reader's new place, so the view goes back to the place they chose.
                    SetOffset(Math.Min(_readingOffset, Bottom));
                }
            }
            if (extentChanged) ContentChanged();
        };
        AttachedToVisualTree += (_, _) => ContentChanged();
        DetachedFromVisualTree += (_, _) => _followMotion?.Stop();
    }

    /// <summary>Runs a move the person asked for - showing something the app has to reveal - and keeps it.</summary>
    public void ShowRequested(Action show)
    {
        // The move is the person's, so the view stops following the end. A following view snaps back to the bottom on the next layout
        // pass, and opening the plan list is one: measured on a 620 px window, the reveal put the answer row inside the 112 px panel and
        // the follow then took the view to the bottom of the extent, which left the answer row 76 px above the panel with only the cue to
        // say so. Jump to latest is the way back to the end, and it now says the view is not there.
        IsFollowing = false;
        JumpToLatestButton.IsVisible = true;
        _appScrollAt = DateTime.UtcNow;
        show();
        // Wherever the reveal landed is the place to keep. BringIntoView can finish in a later pass, and ContentChanged records the final
        // offset inside the window below; this is the place when nothing moved at all.
        _readingOffset = Scroll.Offset.Y;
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
            if (!IsFollowing && DateTime.UtcNow - _appScrollAt < ReaderInputWindow)
            {
                // The person asked for this move; where the view now sits is the place they chose.
                _readingOffset = Scroll.Offset.Y;
                return;
            }
            SetOffset(IsFollowing ? Bottom : Math.Min(_readingOffset, Bottom));
        }, DispatcherPriority.Background);
    }

    // The end is the scroll surface's own limit, not a number this class works out again: ScrollViewer reports the offset it will actually
    // allow in ScrollBarMaximum, and on a machine where that differs from Extent minus Viewport by even one wheel notch, following would never
    // come back on because the view can never reach the number this class invented. Measured on Linux the two agree exactly, which is why the
    // difference only shows up on the platforms whose layout reports them differently.
    private double Bottom => Math.Max(0, Scroll.ScrollBarMaximum.Y);

    private void SetOffset(double offset)
    {
        _appliedOffset = offset;
        _moving = true;
        try { Scroll.Offset = new Vector(0, offset); }
        finally { _moving = false; }
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;
}
