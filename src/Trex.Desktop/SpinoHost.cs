using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

/// <summary>
/// Starts Spino with T-Rex and stops it with the last T-Rex window: its tools (kept running, so every command answers at once), its
/// voice loop, the Ctrl+Alt+Space shortcut, the wake word, the floating orb and Spino's own pointer. Any part that can't
/// start leaves the rest working: without the tools Spino says how to install them; without a voice it still takes typed commands.
/// </summary>
internal static class SpinoHost
{
    private static SpinoWindow? _window;
    private static SpinoVoice? _voice;
    private static GlobalHotkey? _hotkey;
    private static McpSpinoTools? _tools;
    /// <summary>The same with everything T-Rex adds to them; what they hold open ends with them.</summary>
    private static ISpinoTools? _served;
    private static SpinoWake? _wake;
    private static string _loggedWakeProblem = "";
    private static SpinoConversation? _conversation;
    private static SpinoOverlay? _overlay;
    private static TrexCore? _core;

    /// <summary>The wake word listener while it runs, for the Spino page.</summary>
    public static SpinoWake? Wake => _wake;

    public static SpinoWindow? Window => _window;

    /// <summary>The commands Spino runs, for the Terminal of the side panel.</summary>
    public static SpinoTerminalLog Terminal { get; } = new();

    /// <summary>Stops every command Spino is running.</summary>
    public static void StopCommands() => _tools?.Stop();

    /// <summary>The voice loop the orb and the Spino tab share; null until Spino starts.</summary>
    public static SpinoConversation? Conversation => _conversation;

    /// <summary>The browser voice, for listing voices in the settings.</summary>
    public static SpinoVoice? Voice => _voice;

    /// <summary>Raised on the UI thread when Spino starts or stops, so the Spino tab can follow.</summary>
    public static event Action? StartedOrStopped;

    public static void Start(TrexCore core)
    {
        if (_window is not null || !core.Settings.SpinoEnabled) return;
        _core = core;
        try { SpinoWorkStyle.Set(core.Settings.SpinoByHand); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { core.Log.Error("spino_work_style_failed", ex); }
        SpinoUsage.File = Path.Combine(core.Platform.Paths.DataRoot, "spino-usage.json");
        if (SpinoLocator.FindPython() is { } python)
        {
            _tools = new McpSpinoTools(core.Platform, core.Runner, SpinoLocator.Spec(python, core.Settings.SpinoCountryCode, SpinoLocator.SourceFolder()));
            var tools = _tools;
            _ = Task.Run(async () =>
            {
                try { await tools.WarmUpAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { core.Log.Error("spino_tools_start_failed", ex); }
            });
        }
        else core.Log.Write("spino_tools_missing");

        try
        {
            _voice = new SpinoVoice(Path.Combine(core.Platform.Paths.DataRoot, "spino-voice"), SpinoVoice.BrowserLanguage(core.Settings.SpinoTalkLanguage))
            { VoiceName = core.Settings.SpinoVoice };
            _voice.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            core.Log.Error("spino_voice_failed", ex);
            _voice?.Dispose();
            _voice = null;
        }

        // Spino's tools with T-Rex's side panel: a page opens there only when the person asks for it.
        // T-Rex itself is a tool too: Spino offers it a job, and starts it only after the person has answered.
        // Revit's own interface, and the services connected to T-Rex, come in between: each asks for the person's yes itself where one is needed.
        var revit = _tools is null ? null : new SpinoRevitTools(new SpinoPanelTools(_tools, new SpinoSidePanel()), new SpinoRevit(core.AutodeskBridge.Detect));
        var connected = revit is null ? null : SpinoConnectedTools.For(revit, core);
        var trex = connected is null ? null : new SpinoTrexTools(connected, new SpinoTrex(Main));
        ISpinoTools? withPanel = _served = trex;
        _conversation = new SpinoConversation(core, withPanel, _voice, CurrentChat(core, SpinoData.DefaultFolder()));
        _conversation.Said += entry => { if (!entry.FromPerson) return; trex?.PersonSpoke(); revit?.PersonSpoke(); connected?.PersonSpoke(); };
        _conversation.Warm();
        _overlay = new SpinoOverlay();
        void Show(string tool, System.Text.Json.JsonElement arguments)
        {
            if (!core.Settings.SpinoShowActions || !SpinoOverlay.ShowsFor(tool)) return;
            var detail = arguments.ValueKind == System.Text.Json.JsonValueKind.Object
                ? string.Join(" ", arguments.EnumerateObject().Where(p => p.Name is "shape" or "name" or "shortcut" or "app" or "url" or "contact" or "value" or "server"
                        && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                    .Select(p => p.Value.GetString()).Take(1))
                : "";
            var arabic = !core.Settings.SpinoTalkLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
            var places = SpinoPointer.Places(arguments);
            // A step of a request that was ended meanwhile no longer shows.
            Dispatcher.UIThread.Post(() => { if (_conversation?.Activity is SpinoActivity.Thinking or SpinoActivity.Speaking) _overlay?.Begin(tool, SpinoOverlay.Caption(tool, detail, arabic), places); });
        }
        void Shown(IReadOnlyList<(int X, int Y)> points)
        {
            if (core.Settings.SpinoShowActions) Dispatcher.UIThread.Post(() => _overlay?.Finished(points));
        }
        _conversation.Acting += Show;
        _conversation.Traced += (points, _) => Shown(points);
        _conversation.Ended += () => Dispatcher.UIThread.Post(() => _overlay?.Vanish());
        if (_tools is { } hands)
        {
            _conversation.Halt = trex!.Stop;
            _conversation.Nudge = hands.PersonSpoke;
            _conversation.NewRequest = hands.NewRequest;
            // The steps of one call are shown one by one as they happen, and its commands in the Terminal of Spino's side panel.
            hands.Live += happened =>
            {
                _conversation?.ToolsWorking();
                string Text(string name) => happened.TryGetProperty(name, out var value) ? value.ToString() : "";
                switch (Text("kind"))
                {
                    case "step" when happened.TryGetProperty("arguments", out var arguments): Show(Text("tool"), arguments); break;
                    case "stepped" when happened.TryGetProperty("result", out var result): Shown(SpinoTrace.Points(result)); break;
                    default: Terminal.Apply(happened); break;
                }
            };
        }

        _hotkey = new GlobalHotkey();
        var settings = core.Settings;
        var anchor = settings.SpinoOrbX is { } x && settings.SpinoOrbY is { } y ? new PixelPoint(x, y) : (PixelPoint?)null;
        _window = new SpinoWindow(_conversation, _hotkey.Registered ? _hotkey.Label : "Spino's shortcut", anchor)
        { OpenVoiceChat = () => OpenSpinoTab(startConversation: true) };
        _hotkey.Pressed += () => Dispatcher.UIThread.Post(() => { _dismissed = false; _window?.OnShortcut(); });
        _window.HandOff = text => Dispatcher.UIThread.Post(() => OpenInTRex(text));
        _window.OpenTab = () => Dispatcher.UIThread.Post(() => OpenSpinoTab(startConversation: true));
        // Dropped on the X: the window closes and what Spino does ends; it comes back when Spino is called again (shortcut, wake
        // word or a new voice chat).
        _window.Dismissed = () =>
        {
            _dismissed = true;
            _conversation?.End();
            UpdateOrb();
        };
        // Closed from outside (Alt+F4): put away like a drop on the X, and it comes back the same way.
        _window.PutAway += () => _window?.Dismissed?.Invoke();
        _window.Moved = corner =>
        {
            settings.SpinoOrbX = corner.X;
            settings.SpinoOrbY = corner.Y;
            core.SaveSettings(settings);
        };
        _conversation.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (_dismissed && _conversation?.Mode is not null and not SpinoMode.Off) _dismissed = false;
            UpdateOrb();
        });
        // The pointer stays up while a request is worked on, and goes once Spino is done (speaking, listening or idle).
        _conversation.Changed += () =>
        {
            if (_conversation?.Activity is not SpinoActivity.Thinking) Dispatcher.UIThread.Post(() => _overlay?.WorkEnded());
        };
        FollowMainWindow();
        UpdateOrb();
        RestartWakeWord();
        StartedOrStopped?.Invoke();
    }

    /// <summary>The chat open on the Spino side (a new one when none is set yet).</summary>
    internal static SpinoHistory CurrentChat(TrexCore core, string folder)
    {
        if (!SpinoChats.IsValidId(core.Settings.SpinoChat))
        {
            core.Settings.SpinoChat = new SpinoChats(folder).List().FirstOrDefault()?.Id ?? SpinoChats.NewId();
            core.SaveSettings(core.Settings);
        }
        return new SpinoChats(folder).Open(core.Settings.SpinoChat);
    }

    private static MainWindow? _followed;

    private static MainWindow? MainWindowOrNull() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.Windows.OfType<MainWindow>().FirstOrDefault() : null;

    /// <summary>The floating orb follows T-Rex: hidden while T-Rex is in front, shown when it's minimized or another app covers it.</summary>
    private static void FollowMainWindow()
    {
        if (MainWindowOrNull() is not { } main || ReferenceEquals(main, _followed)) return;
        _followed = main;
        void Later() => DispatcherTimer.RunOnce(UpdateOrb, TimeSpan.FromMilliseconds(180));
        main.Activated += (_, _) => Later();
        main.Deactivated += (_, _) => Later();
        main.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Window.WindowStateProperty || e.Property == Visual.IsVisibleProperty) Later(); };
    }

    /// <summary>
    /// True when the orb should be on screen: T-Rex is minimized, hidden or behind another app, or a wake-word request is running
    /// (it shows its answer there wherever the person is).
    /// </summary>
    internal static bool OrbWanted(bool appInFront, SpinoMode mode, bool orbFocused, bool voiceScreenShown = false) =>
        !appInFront || mode == SpinoMode.Wake || orbFocused || mode == SpinoMode.Conversation && !voiceScreenShown;

    /// <summary>
    /// True while the voice chat's own screen is on show. A voice chat goes on while the person opens anything else (settings, T-Rex):
    /// the orb then stands for it.
    /// </summary>
    internal static bool VoiceScreenShown
    {
        get => _voiceScreenShown;
        set { if (_voiceScreenShown == value) return; _voiceScreenShown = value; Dispatcher.UIThread.Post(UpdateOrb); }
    }
    private static bool _voiceScreenShown;
    private static bool _dismissed;

    /// <summary>Shows or hides the orb to match the voice chat (called when it starts or ends).</summary>
    internal static void RefreshOrb() => Dispatcher.UIThread.Post(UpdateOrb);

    private static void UpdateOrb()
    {
        if (_window is not { } window) return;
        var main = MainWindowOrNull();
        var inFront = main is { IsVisible: true, IsActive: true } && main.WindowState != WindowState.Minimized;
        if (!_dismissed && OrbWanted(inFront, _conversation?.Mode ?? SpinoMode.Off, window.IsActive, _voiceScreenShown))
        {
            if (!window.IsVisible) window.Show();
        }
        else if (window.IsVisible) window.Hide();
    }

    /// <summary>Applies changed voice settings to the running voice (language, which voice).</summary>
    public static void ApplySettings()
    {
        _conversation?.Warm();
        if (_core is not { } core || _voice is not { } voice) return;
        voice.Language = SpinoVoice.BrowserLanguage(core.Settings.SpinoTalkLanguage);
        voice.VoiceName = core.Settings.SpinoVoice;
    }

    /// <summary>Starts, restarts (after a sensitivity change) or stops the wake word listener to match the settings.</summary>
    public static void RestartWakeWord()
    {
        _wake?.Dispose();
        _wake = null;
        if (_core is not { } core || _window is null || !core.Settings.SpinoWakeWord) return;
        if (SpinoLocator.FindPython() is not { } python) return;
        try
        {
            var wake = new SpinoWake(core.Platform, python, core.Settings.SpinoWakeSensitivity);
            // Like a smart speaker: "Spino" opens one request (and a few seconds for a follow-up), not a conversation.
            wake.Woke += () => Dispatcher.UIThread.Post(() =>
            {
                if (_window is { Busy: false } window) window.OnShortcut();
            });
            wake.Problem += problem =>
            {
                // The Spino page shows it; the log needs it once, not at every start of the listener.
                if (problem == _loggedWakeProblem) return;
                _loggedWakeProblem = problem;
                core.Log.Write("spino_wake_problem", new { problem });
            };
            wake.Ready += () => core.Log.Write("spino_wake_ready", new { phrases = wake.Phrases });
            _wake = wake;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            core.Log.Error("spino_wake_failed", ex);
        }
    }

    private static MainWindow? Main()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return null;
        if (desktop.Windows.OfType<MainWindow>().FirstOrDefault() is not { } main) return null;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        return main;
    }

    /// <summary>Brings T-Rex to the front with a new chat holding the request, for the person to check and send.</summary>
    internal static void OpenInTRex(string text)
    {
        if (Main() is not { } main) return;
        main.NewRequest();
        main.Page<HomePage>("home").Prefill(text);
    }

    /// <summary>A job a T-Rex agent offered and the person approved: Spino's chat opens and Spino starts on it.</summary>
    internal static void Ask(string request)
    {
        OpenSpinoTab(startConversation: false);
        if (_conversation is { } conversation) _ = conversation.SubmitTextAsync(request);
    }

    /// <summary>Opens the Spino tab; with <paramref name="startConversation"/> the voice chat starts listening at once.</summary>
    internal static void OpenSpinoTab(bool startConversation)
    {
        if (Main() is not { } main) return;
        if (_conversation is null)
        {
            var core = main.Workspace.Core;
            if (!core.Settings.SpinoEnabled) { core.Settings.SpinoEnabled = true; core.SaveSettings(core.Settings); }
            Start(core);
        }
        main.Navigate("spino");
        var page = main.Page<SpinoPage>("spino");
        if (startConversation) page.OpenVoiceChat(); else page.ShowChat();
    }

    public static void Stop()
    {
        _wake?.Dispose();
        _wake = null;
        _hotkey?.Dispose();
        _hotkey = null;
        _conversation?.Dispose();
        _conversation = null;
        _voice?.Dispose();
        _voice = null;
        if (_overlay is { } overlay) { _overlay = null; overlay.Close(); }
        if (_window is { } window) { _window = null; window.Close(); }
        if ((_served ?? _tools) is { } tools) { _served = _tools = null; _ = tools.DisposeAsync().AsTask(); }
        StartedOrStopped?.Invoke();
    }
}
