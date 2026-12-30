using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core.Spino;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;
using Path = Avalonia.Controls.Shapes.Path;

namespace Trex.Desktop.Pages;

/// <summary>
/// Spino's floating button: a glowing orb above every app. Press it (or Ctrl+Alt+Space, or say "Spino") and speak: Spino listens,
/// acts and answers out loud, keeps listening a few seconds for a follow-up, then folds back into the orb. Drag the orb anywhere; it
/// stays there. A message to someone waits on a card with the recipient and the text until the person says or presses "ابعت".
/// The voice chat button opens the Spino tab for a conversation that stays open.
/// </summary>
public sealed class SpinoWindow : SpinoFloatingWindow
{
    private static readonly IBrush Glass = new SolidColorBrush(Color.Parse("#F2111520"));
    private static readonly IBrush EdgeBrush = new SolidColorBrush(Color.Parse("#3348E5C2"));
    private static readonly IBrush Bright = new SolidColorBrush(Color.Parse("#F3F5F8"));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#9AA3B2"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#48E5C2"));
    private static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#FF7A85"));
    private static readonly IBrush CardBrush = new SolidColorBrush(Color.Parse("#1D2433"));
    public const double OrbSize = 58;

    private readonly SpinoConversation? _conversation;
    private readonly string _shortcut;
    private readonly Border _orb;
    private readonly Border _headerOrb;
    private readonly ScaleTransform _orbScale = new(1, 1);
    private readonly Border _panel;
    private readonly TextBlock _status;
    private readonly TextBlock _heard;
    private readonly TextBlock _reply;
    private readonly TextBlock _timing;
    private readonly Border _confirmCard;
    private readonly TextBlock _confirmTo;
    private readonly TextBlock _confirmText;
    private readonly TextBox _input;
    private readonly Button _mic;
    private readonly Button _mute;
    private readonly Button _hush;
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double _level, _phase;
    private PixelPoint? _anchor;        // the bottom-right corner the window keeps while it grows and shrinks
    private Point? _pressedAt;
    private PointerPressedEventArgs? _press;
    private bool _problem, _placing;
    private TaskCompletionSource? _answered;

    /// <summary>What Spino is doing now, for tests and screen readers.</summary>
    public SpinoState State { get; private set; } = SpinoState.Idle;

    public bool Expanded => _panel.IsVisible;

    /// <summary>Opens T-Rex with a request ready to send.</summary>
    public Action<string>? HandOff { get; set; }

    /// <summary>Opens the Spino tab (voice chat and settings).</summary>
    public Action? OpenTab { get; set; }

    /// <summary>The bottom-right corner the person dragged the orb to (screen pixels), for saving.</summary>
    public Action<PixelPoint>? Moved { get; set; }

    /// <summary>True while Spino listens, works or speaks (and two seconds after): the wake word is ignored then.</summary>
    public bool Busy => _conversation?.Busy ?? State == SpinoState.Thinking;

    public string LastReply => _reply.Text ?? "";

    public SpinoWindow(SpinoConversation? conversation, string shortcut, PixelPoint? anchor = null)
    {
        _conversation = conversation;
        _shortcut = shortcut;
        _anchor = anchor;
        Title = "Spino";
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://T-Rex/Assets/trex-256.png"))); }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException or IOException) { }

        _orb = Orb(OrbSize, true);
        _status = Line("", 12, Dim);
        _heard = Line("", 13, Dim);
        _heard.Opacity = 0.85;
        _reply = Line("", 15, Bright);
        _reply.FontWeight = FontWeight.Medium;
        _timing = Line("", 11, Dim);
        _timing.IsVisible = false;
        _confirmTo = Line("", 12, Dim);
        _confirmText = Line("", 14, Bright);
        _confirmCard = ConfirmCard();
        _input = new TextBox
        {
            PlaceholderText = "Type a command, or press " + shortcut + " and talk",
            FontSize = 13, MinHeight = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(14, 7),
            Background = new SolidColorBrush(Color.Parse("#1A2030")), Foreground = Bright, BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(_input, "Type a command for Spino");
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_input.Text)) { var text = _input.Text!; _input.Text = ""; _ = SubmitAsync(text); e.Handled = true; }
            else if (e.Key == Key.Escape) { Collapse(); e.Handled = true; }
        };
        _mic = SmallButton(Icons.Mic, "Listen", ToggleListening);
        // In a voice chat this window is the same voice chat, floating over other apps: the same mute and stop-talking buttons as
        // the voice chat page, and the red button ends it exactly like the page's End.
        _mute = SmallButton(Icons.Mic, "Mute microphone", () => { if (_conversation is { } c) { c.SetMuted(!c.Muted); Follow(); } });
        _hush = SmallButton(Icons.Pause, "Stop Spino talking", () => _conversation?.Hush());
        _mute.IsVisible = _hush.IsVisible = false;
        var chat = SmallButton(Icons.Wave, "Voice chat", () => OpenTab?.Invoke());
        var hide = SmallButton("M6,9 L12,15 L18,9", "Hide Spino", Collapse);

        var title = new TextBlock { Text = "Spino", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Bright };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto"), ColumnSpacing = 8 };
        _headerOrb = Orb(30, false);
        header.Children.Add(_headerOrb);
        var names = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { title, _status } };
        Grid.SetColumn(names, 1); header.Children.Add(names);
        Grid.SetColumn(_mute, 2); header.Children.Add(_mute);
        Grid.SetColumn(_hush, 3); header.Children.Add(_hush);
        Grid.SetColumn(_mic, 4); header.Children.Add(_mic);
        Grid.SetColumn(chat, 5); header.Children.Add(chat);
        Grid.SetColumn(hide, 6); header.Children.Add(hide);
        header.PointerPressed += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };

        // A long answer scrolls inside the panel and its newest words stay in view, so the panel never grows past the screen.
        var words = new FollowScrollView(new ScrollViewer { Content = new StackPanel { Spacing = 10, Children = { _heard, _reply } }, MaxHeight = 360 });
        _panel = new Border
        {
            Width = 380, Padding = new Thickness(16, 14), CornerRadius = new CornerRadius(22), Background = Glass,
            BorderBrush = EdgeBrush, BorderThickness = new Thickness(1), BoxShadow = BoxShadows.Parse("0 18 48 0 #66000000"),
            IsVisible = false,
            Child = new StackPanel { Spacing = 10, Children = { header, words, _timing, _confirmCard, _input } },
        };
        _panel.PointerEntered += (_, _) => _collapseTimer.Stop();
        _panel.PointerExited += (_, _) => RestartCollapseTimer();

        // What Spino hears and says shows as a line beside the orb; the full panel opens only when the orb is clicked.
        _captionText = Line("", 13.5, Bright);
        _captionText.MaxWidth = 300;
        _caption = new Border
        {
            Child = _captionText, Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(16), Background = Glass,
            BorderBrush = EdgeBrush, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
            Margin = new Thickness(0, 0, 10, 0),
        };
        _caption.PointerPressed += (_, _) => { Expand(); HideCaption(); };
        _captionTimer.Tick += (_, _) => { _captionTimer.Stop(); HideCaption(); };
        var orbRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _caption, _orb } };
        orbRow.Bind(IsVisibleProperty, _orb.GetObservable(IsVisibleProperty));
        // Room around the orb for its glow, so it is never cut off at the edge of the window.
        var root = new Grid { Margin = new Thickness(22) };
        root.Children.Add(_panel);
        root.Children.Add(orbRow);
        Content = root;

        // Press to listen; drag to move it anywhere.
        _orb.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _pressedAt = e.GetPosition(this);
            _press = e;
        };
        _orb.PointerMoved += (_, e) =>
        {
            if (_pressedAt is not { } start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - start.X) + Math.Abs(now.Y - start.Y) < 6) return;
            _pressedAt = null;
            // Windows moves the window from the press that is still held down.
            if (_press is { } press) BeginMoveDrag(press);
            _press = null;
        };
        _orb.PointerReleased += (_, _) =>
        {
            _press = null;
            if (_pressedAt is null) return;
            _pressedAt = null;
            ClickOrb();
        };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (State is SpinoState.Answered or SpinoState.Idle or SpinoState.Problem && !_input.IsFocused && _conversation?.Mode != SpinoMode.Conversation) Collapse();
        };
        _pulse.Tick += (_, _) => Animate();
        _pulse.Start();

        if (_conversation is { } c)
        {
            c.Level += level => _level = Math.Max(_level, level);
            c.Partial += said => Dispatcher.UIThread.Post(() => ShowHearing(said));
            c.Saying += said => Dispatcher.UIThread.Post(() => { if (c.Activity != SpinoActivity.Idle) ShowAnswering(said); });
            c.Changed += () => Dispatcher.UIThread.Post(Follow);
            c.Said += entry => Dispatcher.UIThread.Post(() => OnSaid(entry));
            c.PendingChanged += pending => Dispatcher.UIThread.Post(() => ShowPending(pending));
            c.Problem += problem => Dispatcher.UIThread.Post(() => { _problem = true; SetState(SpinoState.Problem, problem); Caption(problem); RestartCollapseTimer(); });
            c.Handoff += text => Dispatcher.UIThread.Post(() => HandOff?.Invoke(text));
        }
        SetState(SpinoState.Idle);
        Opened += (_, _) => Place();
        PositionChanged += (_, _) => { RememberCorner(); Dragged(); };
        _dropTimer.Tick += (_, _) => DragMaybeOver();
    }

    // ── drag to the X to close ──────────────────────────────────────────

    /// <summary>Closes the floating window (dropped on the X): the host hides it and ends what Spino is doing.</summary>
    public Action? Dismissed { get; set; }

    private readonly DispatcherTimer _dropTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private DropTarget? _target;
    private DateTime _lastMove;

    /// <summary>While the person drags the window, an X waits at the bottom middle of the screen it is on.</summary>
    private void Dragged()
    {
        if (_placing || !IsVisible) return;
        _lastMove = DateTime.UtcNow;
        if ((Screens?.ScreenFromWindow(this) ?? Screens?.Primary) is not { } screen) return;
        _target ??= new DropTarget();
        _target.ShowOn(screen);
        _target.Hot = OverTarget();
        _dropTimer.Start();
    }

    private bool OverTarget()
    {
        if (_target is not { IsVisible: true } target || (Screens?.ScreenFromWindow(this) ?? Screens?.Primary) is not { } screen) return false;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        // The orb sits in the window's bottom-right corner (inside its glow margin), so that is the point that drops.
        var orb = Expanded
            ? new PixelPoint(Position.X + size.Width / 2, Position.Y + size.Height / 2)
            : new PixelPoint(Position.X + size.Width - (int)((22 + OrbSize / 2) * screen.Scaling), Position.Y + size.Height - (int)((22 + OrbSize / 2) * screen.Scaling));
        return target.Contains(orb, screen.Scaling);
    }

    /// <summary>The drag is over when the button is up and the window has rested: dropped on the X, the window closes.</summary>
    private void DragMaybeOver()
    {
        if (_target is not { } target) { _dropTimer.Stop(); return; }
        target.Hot = OverTarget();
        if (LeftButtonDown() || DateTime.UtcNow - _lastMove < TimeSpan.FromMilliseconds(OperatingSystem.IsWindows() ? 60 : 450)) return;
        _dropTimer.Stop();
        var drop = target.Hot;
        target.Hide();
        if (!drop) return;
        Collapse();
        Hide();
        Dismissed?.Invoke();
    }

    private static bool LeftButtonDown() => OperatingSystem.IsWindows() && (GetAsyncKeyState(0x01) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    /// <summary>For tests: whether a drop where the window is now would close it.</summary>
    internal bool WouldClose => OverTarget();

    /// <summary>For tests: the middle of the X while it shows (screen pixels).</summary>
    internal PixelPoint? TargetCentre => _target is { IsVisible: true } target
        ? new PixelPoint(target.Position.X + (int)(target.Width * Scaling() / 2), target.Position.Y + (int)(target.Height * Scaling() / 2)) : null;

    /// <summary>For tests: moves the window so the orb's middle is at a screen point, as a drag does.</summary>
    internal void DragOrbTo(PixelPoint orb)
    {
        var scaling = Scaling();
        var size = PixelSize.FromSize(Bounds.Size, scaling);
        var inset = (int)((22 + OrbSize / 2) * scaling);
        Position = new PixelPoint(orb.X - size.Width + inset, orb.Y - size.Height + inset);
    }

    private double Scaling() => (Screens?.ScreenFromWindow(this) ?? Screens?.Primary)?.Scaling ?? 1;

    /// <summary>A round X at the bottom middle of the screen; it lights up red when the orb is over it.</summary>
    private sealed class DropTarget : Window
    {
        private const double Size = 76;
        private readonly Border _circle;
        private bool _hot;

        public DropTarget()
        {
            WindowDecorations = WindowDecorations.None;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; CanResize = false;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            Width = Height = Size + 24;
            IsHitTestVisible = false;
            _circle = new Border
            {
                Width = Size, Height = Size, CornerRadius = new CornerRadius(Size / 2), Background = new SolidColorBrush(Color.Parse("#E6111520")),
                BorderBrush = new SolidColorBrush(Color.Parse("#88FF7A85")), BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                BoxShadow = BoxShadows.Parse("0 10 30 0 #66000000"),
                Child = new Path
                {
                    Data = Geometry.Parse("M7,7 L17,17 M17,7 L7,17"), Stroke = Brushes.White, StrokeThickness = 2.6,
                    StrokeLineCap = PenLineCap.Round, Width = 26, Height = 26, Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            AutomationProperties.SetName(_circle, "Drop here to close Spino");
            Content = _circle;
        }

        public bool Hot
        {
            get => _hot;
            set
            {
                if (_hot == value) return;
                _hot = value;
                _circle.Background = new SolidColorBrush(Color.Parse(value ? "#F2E5484D" : "#E6111520"));
                _circle.RenderTransform = new ScaleTransform(value ? 1.18 : 1, value ? 1.18 : 1);
            }
        }

        public void ShowOn(Avalonia.Platform.Screen screen)
        {
            var area = screen.WorkingArea;
            var side = (int)(Width * screen.Scaling);
            var at = new PixelPoint(area.X + area.Width / 2 - side / 2, area.Bottom - side - (int)(28 * screen.Scaling));
            if (Position != at) Position = at;
            if (!IsVisible) Show();
        }

        /// <summary>Whether a screen point is on the X (with some room around it, so a drop near it counts).</summary>
        public bool Contains(PixelPoint point, double scaling)
        {
            var side = (int)(Width * scaling);
            var room = (int)(40 * scaling);
            return point.X >= Position.X - room && point.X <= Position.X + side + room
                && point.Y >= Position.Y - room && point.Y <= Position.Y + side + room;
        }
    }

    /// <summary>
    /// The shortcut or the wake word: listen for a request (or stop listening). Only the orb and a line beside it show; the panel
    /// opens when the person clicks the orb.
    /// </summary>
    /// <summary>Brings back the running voice chat's screen (set by the host).</summary>
    public Action? OpenVoiceChat { get; set; }

    /// <summary>A press of the orb, for tests: the same as a click.</summary>
    internal void ClickOrb()
    {
        // During a voice chat the orb is that same voice chat: a click opens its small window here (mute, stop talking, end), and
        // nothing restarts.
        if (_conversation?.Mode == SpinoMode.Conversation) { Expand(); Follow(); return; }
        Expand();
        StartListening();
    }

    public void OnShortcut()
    {
        if (_conversation?.Mode == SpinoMode.Conversation) { OpenVoiceChat?.Invoke(); return; }
        if (!IsVisible) Show();
        if (_conversation is { Mode: not SpinoMode.Off } c && State == SpinoState.Listening) { c.Stop(); HideCaption(); return; }
        _problem = false;
        if (_conversation is null) { SetState(SpinoState.Problem, SpinoLocator.InstallHint); Caption(SpinoLocator.InstallHint); return; }
        _heard.Text = "";
        _conversation.Start(SpinoMode.Wake);
        Follow();
        if (_conversation.Mode != SpinoMode.Off) Caption("Listening…", keep: true);
    }

    private readonly Border _caption;
    private readonly TextBlock _captionText;
    private readonly DispatcherTimer _captionTimer = new() { Interval = TimeSpan.FromSeconds(7) };

    /// <summary>The line beside the orb, for tests.</summary>
    public string CaptionText => _caption.IsVisible ? _captionText.Text ?? "" : "";

    /// <summary>Shows a line beside the orb (what was heard or said) for a few seconds, without opening the panel.</summary>
    private void Caption(string text, bool keep = false)
    {
        if (_panel.IsVisible || string.IsNullOrWhiteSpace(text)) return;
        _captionText.Text = text.Length > 160 ? text[..160] + "…" : text;
        Flow(_captionText);
        _caption.IsVisible = true;
        _captionTimer.Stop();
        if (!keep) _captionTimer.Start();
    }

    /// <summary>The person's words as they say them, beside the orb and in the panel.</summary>
    internal void ShowHearing(string words)
    {
        _heard.Text = words;
        Flow(_heard);
        Caption(Newest(words));
    }

    /// <summary>Spino's answer as it is written.</summary>
    internal void ShowAnswering(string words)
    {
        _reply.Text = words;
        _reply.Foreground = Bright;
        Flow(_reply);
        Caption(words, keep: true);
    }

    /// <summary>The end of what is being said: in a long sentence the word just spoken is the one to see.</summary>
    internal static string Newest(string words)
    {
        const int Room = 150;
        if (words.Length <= Room) return words;
        var cut = words.IndexOf(' ', words.Length - Room);
        return "…" + words[(cut < 0 ? words.Length - Room : cut + 1)..];
    }

    private void HideCaption()
    {
        _captionTimer.Stop();
        _caption.IsVisible = false;
    }

    public void Expand()
    {
        HideCaption();
        if (_panel.IsVisible) return;
        _orb.IsVisible = false;
        _panel.IsVisible = true;
        _collapseTimer.Stop();
    }

    public void Collapse()
    {
        if (_conversation?.Mode == SpinoMode.Wake) _conversation.Stop();
        _panel.IsVisible = false;
        _orb.IsVisible = true;
    }

    private void ToggleListening()
    {
        // The red button stops everything, as the voice chat's End does: listening, Spino's voice, the request it is working on and any
        // waiting behind it. (Muting is the mute button's.)
        if (_conversation is { } c && (c.Mode != SpinoMode.Off || c.Activity is SpinoActivity.Thinking or SpinoActivity.Speaking))
        {
            c.End();
            HideCaption();
            Follow();
            return;
        }
        StartListening();
    }

    /// <summary>The panel's mic button, for tests.</summary>
    internal void PressMic() => ToggleListening();

    private void StartListening()
    {
        Expand();
        _problem = false;
        if (_conversation is null)
        {
            SetState(SpinoState.Problem, SpinoLocator.InstallHint);
            _input.Focus();
            return;
        }
        _heard.Text = "";
        _conversation.Start(SpinoMode.Wake);
        Follow();
    }

    /// <summary>Runs one typed command and shows and speaks the answer.</summary>
    public async Task SubmitAsync(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        Expand();
        _heard.Text = "› " + text;
        Flow(_heard);
        if (_conversation is null) { SetState(SpinoState.Problem, SpinoLocator.InstallHint); return; }
        var answered = _answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetState(SpinoState.Thinking);
        await Task.Run(() => _conversation.SubmitTextAsync(text));
        await Task.WhenAny(answered.Task, Task.Delay(2000));
    }

    private void OnSaid(SpinoHistoryEntry entry)
    {
        if (entry.FromPerson)
        {
            _heard.Text = entry.Text;
            Flow(_heard);
            Caption("« " + Newest(entry.Text) + " »", keep: true);
            return;
        }
        Caption(entry.Text);
        _reply.Text = entry.Text;
        Flow(_reply);
        _timing.Text = entry.Timings?.Line() ?? "";
        _timing.IsVisible = _timing.Text.Length > 0;
        _problem = false;
        _reply.Foreground = Bright;
        SetState(_conversation?.Engine?.Pending is not null ? SpinoState.Confirming : SpinoState.Answered);
        RestartCollapseTimer();
        _answered?.TrySetResult();
    }

    private void ShowPending(SpinoPendingMessage? pending)
    {
        _confirmCard.IsVisible = pending is not null;
        if (pending is null) return;
        _confirmTo.Text = "To " + pending.To;
        _confirmText.Text = pending.Text;
        Flow(_confirmText);
        Caption("Message to " + pending.To + " waits for your OK. Click here.", keep: true);
        SetState(SpinoState.Confirming);
    }

    /// <summary>Matches the window's state to what the voice loop is doing.</summary>
    private void Follow()
    {
        if (_conversation is not { } c) return;
        var state = c.Activity switch
        {
            SpinoActivity.Listening or SpinoActivity.Hearing => SpinoState.Listening,
            SpinoActivity.Thinking => SpinoState.Thinking,
            SpinoActivity.Speaking => SpinoState.Speaking,
            _ => _problem ? SpinoState.Problem : State is SpinoState.Listening or SpinoState.Thinking or SpinoState.Speaking ? SpinoState.Answered : State,
        };
        if (c.Engine?.Pending is not null && state is SpinoState.Answered) state = SpinoState.Confirming;
        if (state != State || state == SpinoState.Listening) SetState(state);
        ShowMuted();   // muted or not shows at once, also while Spino is thinking or speaking
        if (c.Mode == SpinoMode.Off && c.Activity == SpinoActivity.Idle) RestartCollapseTimer();
    }

    private void RestartCollapseTimer()
    {
        _collapseTimer.Stop();
        if (State is SpinoState.Answered or SpinoState.Idle or SpinoState.Problem) _collapseTimer.Start();
    }

    private void SetState(SpinoState state, string? status = null)
    {
        State = state;
        // The same colours as the voice chat's orb, from what Spino is doing now: listening, hearing, thinking, speaking.
        if (_conversation is { } spino && (spino.Mode != SpinoMode.Off || spino.Activity != SpinoActivity.Idle))
            _orb.Background = _headerOrb.Background = SpinoPage.OrbFill(spino.Activity);
        else _orb.Background = _headerOrb.Background = IdleGlow;
        _status.Text = status ?? StatusFor(state);
        Flow(_status);
        _status.Foreground = state == SpinoState.Problem ? Danger : Dim;
        // While Spino listens, works or talks, the mic button is the red stop button.
        var active = _conversation is { } now && (now.Mode != SpinoMode.Off || now.Activity is SpinoActivity.Thinking or SpinoActivity.Speaking);
        var talking = _conversation is { Mode: SpinoMode.Conversation };
        _mute.IsVisible = _hush.IsVisible = talking;
        ShowMuted();
        _mic.Classes.Set("live", active);
        if (_mic.Content is Path glyph) glyph.Data = Geometry.Parse(active ? Icons.Stop : Icons.Mic);
        _mic.Background = new SolidColorBrush(Color.Parse(active ? "#E5484D" : "#1F2636"));
        AutomationProperties.SetName(_mic, active ? (talking ? "End voice chat" : "Stop") : "Listen");
        ToolTip.SetTip(_mic, active ? (talking ? "End" : "Stop") : "Listen");
    }

    /// <summary>The mute button as the microphone is now: crossed out and red while muted (the icon itself, which hovering doesn't hide).</summary>
    private void ShowMuted()
    {
        var muted = _conversation?.Muted == true;
        if (_mute.Content is Path glyph)
        {
            glyph.Data = Geometry.Parse(muted ? Icons.MicOff : Icons.Mic);
            glyph.Stroke = muted ? Danger : Bright;
        }
        _mute.Background = new SolidColorBrush(Color.Parse(muted ? "#3A4256" : "#1F2636"));
        var name = muted ? "Unmute microphone" : "Mute microphone";
        AutomationProperties.SetName(_mute, name);
        ToolTip.SetTip(_mute, name);
    }

    private string StatusFor(SpinoState state) => state switch
    {
        SpinoState.Listening => _conversation?.Muted == true ? "Microphone muted" : "Listening...",
        SpinoState.Thinking => "One moment...",
        SpinoState.Speaking => "Speaking...",
        SpinoState.Confirming => "Waiting for you",
        SpinoState.Problem => "Problem",
        SpinoState.Answered => "OK",
        _ => "Ready. " + _shortcut,
    };

    /// <summary>The orb breathes while idle, follows the voice while listening, and pulses while thinking.</summary>
    private void Animate()
    {
        _phase += 0.08;
        var target = State switch
        {
            SpinoState.Listening => 1 + Math.Min(0.35, _level * 0.6),
            SpinoState.Thinking => 1 + 0.06 * Math.Sin(_phase * 3),
            SpinoState.Speaking => 1 + 0.05 * Math.Abs(Math.Sin(_phase * 2)),
            _ => 1 + 0.03 * Math.Sin(_phase),
        };
        _orbScale.ScaleX = _orbScale.ScaleY = _orbScale.ScaleX + (target - _orbScale.ScaleX) * 0.35;
        _level *= 0.85;
    }

    // ── where it sits ───────────────────────────────────────────────────

    /// <summary>Puts the window so its bottom-right corner is at the saved spot (or the screen's corner), inside the screen.</summary>
    private void Place()
    {
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        var corner = _anchor ?? new PixelPoint(area.Right, area.Bottom);
        var x = Math.Clamp(corner.X - size.Width, area.X, Math.Max(area.X, area.Right - size.Width));
        var y = Math.Clamp(corner.Y - size.Height, area.Y, Math.Max(area.Y, area.Bottom - size.Height));
        _placing = true;
        Position = new PixelPoint(x, y);
        _placing = false;
    }

    /// <summary>After the person drags it, the new bottom-right corner is remembered.</summary>
    private void RememberCorner()
    {
        if (_placing || (Screens?.ScreenFromWindow(this) ?? Screens?.Primary) is not { } screen) return;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        var corner = new PixelPoint(Position.X + size.Width, Position.Y + size.Height);
        if (_anchor == corner) return;
        _anchor = corner;
        Moved?.Invoke(corner);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == ClientSizeProperty) Dispatcher.UIThread.Post(Place, DispatcherPriority.Background);
    }

    protected override void OnClosed(EventArgs e)
    {
        _dropTimer.Stop();
        _target?.Close();
        _pulse.Stop();
        _collapseTimer.Stop();
        base.OnClosed(e);
    }

    // ── pieces ──────────────────────────────────────────────────────────

    /// <summary>The glowing orb with a microphone in its exact centre: the icon's own 24x24 canvas, scaled as one piece.</summary>
    private static readonly IBrush IdleGlow = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#48E5C2"), 0), new GradientStop(Color.Parse("#4F7CFF"), 0.55), new GradientStop(Color.Parse("#9B5CFF"), 1) },
    };

    internal static Border OrbShape(double size)
    {
        var glow = IdleGlow;
        var mark = new Viewbox
        {
            Width = size * 0.46, Height = size * 0.46, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas
            {
                Width = 24, Height = 24,
                Children = { new Path { Data = Geometry.Parse(Icons.Mic), Stroke = Brushes.White, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round } },
            },
        };
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = glow, Cursor = new Cursor(StandardCursorType.Hand),
            BoxShadow = BoxShadows.Parse($"0 0 {size * 0.32:0} 0 #6648E5C2"), Child = mark,
        };
    }

    private Border Orb(double size, bool main)
    {
        var orb = OrbShape(size);
        if (main)
        {
            orb.HorizontalAlignment = HorizontalAlignment.Right;
            orb.VerticalAlignment = VerticalAlignment.Bottom;
            orb.RenderTransform = _orbScale;
            orb.RenderTransformOrigin = RelativePoint.Center;
            ToolTip.SetTip(orb, "Spino: press and talk (" + _shortcut + "). Drag it anywhere.");
            AutomationProperties.SetName(orb, "Spino: press and speak");
        }
        else
        {
            orb.HorizontalAlignment = HorizontalAlignment.Left;
            orb.VerticalAlignment = VerticalAlignment.Center;
        }
        return orb;
    }

    private Border ConfirmCard()
    {
        var send = new Button
        {
            Content = "Send", Background = Accent, Foreground = new SolidColorBrush(Color.Parse("#06231C")), FontWeight = FontWeight.SemiBold,
            CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 6),
        };
        send.Click += (_, _) => { if (_conversation is { } c) _ = Task.Run(c.ConfirmAsync); };
        AutomationProperties.SetName(send, "Send the message");
        var cancel = new Button { Content = "Cancel", Background = Brushes.Transparent, Foreground = Dim, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6) };
        cancel.Click += (_, _) => { _confirmCard.IsVisible = false; if (_conversation is { } c) _ = Task.Run(c.CancelPendingAsync); };
        AutomationProperties.SetName(cancel, "Don't send");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, send } };
        return new Border
        {
            Background = CardBrush, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 10), IsVisible = false,
            Child = new StackPanel { Spacing = 6, Children = { _confirmTo, _confirmText, buttons } },
        };
    }

    private static Button SmallButton(string icon, string name, Action onClick)
    {
        var button = new Button
        {
            Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.Parse("#1F2636")),
            Content = new Path { Data = Geometry.Parse(icon), Stroke = Bright, StrokeThickness = 1.6, Width = 14, Height = 14, Stretch = Stretch.Uniform },
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => onClick();
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static TextBlock Line(string text, double size, IBrush brush) =>
        new() { Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap, MaxWidth = 348 };

    /// <summary>Arabic reads right to left, English left to right, line by line.</summary>
    internal static void Flow(TextBlock block)
    {
        block.FlowDirection = RtlText.IsRtl(block.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        block.TextAlignment = TextAlignment.Left;
    }
}

public enum SpinoState { Idle, Listening, Thinking, Speaking, Answered, Confirming, Problem }
