using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The voice chat screen, after the graduation project's voice window in T-Rex's look: what Spino is doing at the top, a large orb
/// that changes colour with it (listening, hearing, thinking, speaking, muted) and moves with the voice, the last few lines said on
/// both sides, and three buttons: mute, stop Spino talking, and end the chat. It opens only from the voice chat buttons and closes when
/// the chat ends, from here or anywhere else.
/// </summary>
public sealed partial class SpinoPage
{
    private Control? _voiceView;
    private readonly TextBlock _voiceStatus = new() { FontSize = 17, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _voiceHint = new() { FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    private readonly Ellipse _orbCore = new() { Width = 150, Height = 150 };
    private readonly Ellipse _orbRing = new() { Width = 196, Height = 196, StrokeThickness = 3, Opacity = 0.5 };
    private readonly StackPanel _voiceLines = Kit.Column(10);
    // What is being said now, word by word: the person's words, and Spino's answer while it is written.
    private readonly TextBlock _voiceLive = VoiceLine(), _voiceAnswer = VoiceLine();
    private readonly TextBlock _voiceEmpty = VoiceLine();
    private const int VoiceLineLimit = 40;
    private readonly Button _muteButton = new();
    private readonly TextBlock _muteLabel = Kit.Text("Mute", "caption", "Text2Brush");
    private readonly Button _hushButton = new();
    private readonly DispatcherTimer _orbClock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _voiceLevel, _orbScale = 1, _orbPhase;

    internal Control VoiceView => _voiceView ??= BuildVoice();

    /// <summary>The voice chat screen's status line, for tests.</summary>
    internal string VoiceStatus => _voiceStatus.Text ?? "";

    // Mute only stops Spino hearing the person: the orb keeps showing what Spino is doing, the same as when it can hear.
    internal static (string Light, string Dark) OrbColors(SpinoActivity activity) => activity switch
    {
        SpinoActivity.Hearing => ("#A5B4FC", "#4338CA"),
        SpinoActivity.Thinking => ("#F9A8D4", "#BE185D"),
        SpinoActivity.Speaking => ("#6EE7B7", "#059669"),
        _ => ("#7DD3FC", "#0369A1"),
    };

    /// <summary>The orb's colour for what Spino is doing: the voice chat's orb and the floating one use exactly this.</summary>
    internal static IBrush OrbFill(SpinoActivity activity)
    {
        var (light, dark) = OrbColors(activity);
        return new RadialGradientBrush
        {
            Center = new RelativePoint(0.3, 0.3, RelativeUnit.Relative), GradientOrigin = new RelativePoint(0.3, 0.3, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.9, RelativeUnit.Relative), RadiusY = new RelativeScalar(0.9, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse(light), 0), new GradientStop(Color.Parse(dark), 1) },
        };
    }

    private Control BuildVoice()
    {
        _voiceHint.Classes.Add("small");
        var orb = new Grid { Width = 230, Height = 230, HorizontalAlignment = HorizontalAlignment.Center, Children = { _orbRing, _orbCore } };
        _orbRing.HorizontalAlignment = _orbCore.HorizontalAlignment = HorizontalAlignment.Center;
        _orbRing.VerticalAlignment = _orbCore.VerticalAlignment = VerticalAlignment.Center;
        _orbCore.RenderTransform = new ScaleTransform(1, 1);
        _orbRing.RenderTransform = new ScaleTransform(1, 1);
        AutomationProperties.SetName(orb, "Spino voice");

        Button Round(Button button, string icon, string name, string tip, Action click, string? brush = null)
        {
            button.Content = Kit.Icon(icon, 20, brush ?? "Text2Brush");
            button.Width = 56; button.Height = 56; button.CornerRadius = new CornerRadius(28);
            button.HorizontalContentAlignment = HorizontalAlignment.Center; button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Padding = new Thickness(0);
            button.Click += (_, _) => click();
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, tip);
            return button;
        }
        Round(_muteButton, Icons.Mic, "Mute microphone", "Mute", () =>
        {
            if (SpinoHost.Conversation is { } c) c.SetMuted(!c.Muted);
            UpdateVoice();
        });
        Round(_hushButton, Icons.Pause, "Stop Spino talking", "Stop talking", () => SpinoHost.Conversation?.Hush());
        var end = Round(new Button(), Icons.Close, "End voice chat", "End", EndVoiceChat, "AccentTextBrush");
        end.Background = new SolidColorBrush(Color.Parse("#E5484D"));
        var endLabel = Kit.Text("End", "caption", "Text2Brush");
        endLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var buttons = Kit.Row(22,
            Kit.Column(4, _muteButton, Center(_muteLabel)),
            Kit.Column(4, _hushButton, Center(Kit.Text("Stop talking", "caption", "Text2Brush"))),
            Kit.Column(4, end, endLabel));
        buttons.HorizontalAlignment = HorizontalAlignment.Center;

        _voiceAnswer.Res(TextBlock.ForegroundProperty, "AccentBrush");
        _voiceEmpty.Text = "What you and Spino say shows here.";
        _voiceEmpty.Res(TextBlock.ForegroundProperty, "Text2Brush");
        // The words have the room the orb and the buttons leave, and the newest one stays in view while either side talks.
        var transcript = new Border
        {
            Child = new FollowScrollView(new ScrollViewer { Content = Kit.Column(10, _voiceEmpty, _voiceLines, _voiceLive, _voiceAnswer) }),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(20, 16), MinHeight = 110,
        };
        transcript.Res(Border.BackgroundProperty, "Surface2Brush");
        var orbBox = new Viewbox { Child = orb, Height = 200 };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 14, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var (part, row) in new (Control, int)[] { (_voiceStatus, 0), (orbBox, 1), (_voiceHint, 2), (transcript, 3), (buttons, 4) }) { Grid.SetRow(part, row); layout.Children.Add(part); }
        layout.SizeChanged += (_, e) => orbBox.Height = Math.Clamp(e.NewSize.Height * 0.25, 90, 210);
        _orbClock.Tick += (_, _) => AnimateOrb();
        layout.AttachedToVisualTree += (_, _) => _orbClock.Start();
        layout.DetachedFromVisualTree += (_, _) => _orbClock.Stop();
        layout.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { EndVoiceChat(); e.Handled = true; } };
        ShowVoiceLive(_voiceLive, "");
        ShowVoiceLive(_voiceAnswer, "");
        UpdateVoice();
        return layout;
    }

    private static TextBlock VoiceLine() => new() { FontSize = 16, LineHeight = 25, TextWrapping = TextWrapping.Wrap };

    private static Control Center(Control control) { control.HorizontalAlignment = HorizontalAlignment.Center; return control; }

    /// <summary>Matches the screen to what Spino is doing.</summary>
    private void UpdateVoice()
    {
        if (_voiceView is null) return;
        var conversation = SpinoHost.Conversation;
        var activity = conversation?.Activity ?? SpinoActivity.Idle;
        var muted = conversation?.Muted == true;
        _voiceStatus.Text = conversation is null ? "Spino is off"
            : conversation.Mode != SpinoMode.Conversation ? "Voice chat ended"
            : activity switch
            {
                SpinoActivity.Hearing when !muted => "Listening…",
                SpinoActivity.Thinking => "Thinking…",
                SpinoActivity.Speaking => "Speaking…",
                _ => muted ? "Microphone muted" : "Listening. Talk whenever you're ready",
            };
        _voiceHint.Text = muted ? "Press Unmute so Spino can hear you."
            : activity == SpinoActivity.Speaking && !Workspace.Core.Settings.SpinoBargeIn ? "Spino doesn't listen while it talks, so it never hears itself. Press Stop talking to cut in."
            : "Speak naturally. Press End when you're done.";
        var (light, _) = OrbColors(activity);
        _orbCore.Fill = OrbFill(activity);
        _orbRing.Stroke = new SolidColorBrush(Color.Parse(light));
        _muteButton.Content = Kit.Icon(muted ? Icons.MicOff : Icons.Mic, 20, muted ? "DangerBrush" : "Text2Brush");
        _muteButton.Classes.Set("active", muted);
        _muteLabel.Text = muted ? "Unmute" : "Mute";
        AutomationProperties.SetName(_muteButton, muted ? "Unmute microphone" : "Mute microphone");
        _hushButton.IsEnabled = activity == SpinoActivity.Speaking;
        if (activity is SpinoActivity.Idle or SpinoActivity.Listening) ShowVoiceLive(_voiceAnswer, "");   // an answer that was stopped leaves nothing behind
    }

    /// <summary>The orb breathes when idle, swells with the voice while hearing, and pulses while thinking.</summary>
    private void AnimateOrb()
    {
        _orbPhase += 0.08;
        var conversation = SpinoHost.Conversation;
        var activity = conversation?.Activity ?? SpinoActivity.Idle;
        var target = activity switch
            {
                SpinoActivity.Hearing or SpinoActivity.Listening => 1 + Math.Min(0.28, _voiceLevel * 0.5),
                SpinoActivity.Thinking => 1 + 0.05 * Math.Sin(_orbPhase * 2.4),
                SpinoActivity.Speaking => 1.04 + 0.05 * Math.Sin(_orbPhase * 3.2),
                _ => 1 + 0.02 * Math.Sin(_orbPhase),
            };
        _voiceLevel *= 0.82;
        _orbScale += (target - _orbScale) * 0.25;
        if (_orbCore.RenderTransform is ScaleTransform core) { core.ScaleX = core.ScaleY = _orbScale; }
        if (_orbRing.RenderTransform is ScaleTransform ring) { ring.ScaleX = ring.ScaleY = 0.92 + (_orbScale - 1) * 1.8; }
        _orbRing.Opacity = activity is SpinoActivity.Hearing ? 0.85 : 0.4;
    }

    internal void VoiceHeard(string words) => ShowVoiceLive(_voiceLive, words, "You: ");

    /// <summary>Spino's answer in the voice chat while it is written; the finished line takes its place.</summary>
    internal void VoiceAnswering(string words) => ShowVoiceLive(_voiceAnswer, words, "Spino: ");

    private void ShowVoiceLive(TextBlock line, string words, string who = "")
    {
        line.Text = words.Length == 0 ? "" : who + words;
        line.FlowDirection = RtlText.IsRtl(words) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        line.IsVisible = words.Length > 0;
        _voiceEmpty.IsVisible = _voiceLines.Children.Count == 0 && !_voiceLive.IsVisible && !_voiceAnswer.IsVisible;
    }

    /// <summary>
    /// The voice chat belongs to the open chat: its transcript shows that chat's own last lines (none in a new chat), never another chat's.
    /// </summary>
    internal void ShowChatInVoice(IReadOnlyList<SpinoHistoryEntry> entries)
    {
        _voiceLines.Children.Clear();
        foreach (var entry in entries.TakeLast(VoiceLineLimit)) VoiceSaid(entry);
        ShowVoiceLive(_voiceLive, "");
        ShowVoiceLive(_voiceAnswer, "");
    }

    /// <summary>The voice chat transcript's lines, for tests.</summary>
    internal int VoiceLineCount => _voiceLines.Children.Count;

    private void VoiceSaid(SpinoHistoryEntry entry)
    {
        var line = VoiceLine();
        line.Text = (entry.FromPerson ? "You: " : "Spino: ") + entry.Text;
        line.FlowDirection = RtlText.IsRtl(entry.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (!entry.FromPerson) line.Res(TextBlock.ForegroundProperty, "AccentBrush");
        _voiceLines.Children.Add(line);
        while (_voiceLines.Children.Count > VoiceLineLimit) _voiceLines.Children.RemoveAt(0);
        ShowVoiceLive(entry.FromPerson ? _voiceLive : _voiceAnswer, "");
    }

    /// <summary>A sound that was not taken as a request: said quietly, so the person knows Spino heard something and chose to ignore it.</summary>
    private void VoiceIgnored(string reason)
    {
        if (_voiceView is null) return;
        ShowVoiceLive(_voiceLive, reason switch
        {
            "Spino's own voice" => "(heard my own voice, ignored)",
            "heard twice" => "(heard the same words again, ignored)",
            _ => "(unclear sound, ignored)",
        });
    }
}
