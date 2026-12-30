using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Spino;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// T-Rex's Spino tab, in five parts: the voice chat (a conversation that stays open, with its history), the contacts Spino knows
/// (with nicknames such as "ماما"), routines the person names and runs by voice, today's tasks, and Spino's settings (language,
/// the fast model and speech service with their keys, voice, microphone, wake word). Everything stays on this computer.
/// </summary>
public sealed partial class SpinoPage(MainWindow window) : AppPage(window)
{
    private SpinoData? _data;

    // Chat
    private readonly StackPanel _chat = Kit.Column(16);
    private readonly ScrollViewer _chatScroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly TextBlock _live = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _chatState = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _chatInput = Field("Message Spino", "Message Spino");
    private readonly Border _pending = new() { IsVisible = false, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10) };
    private readonly Button _talk = new();
    private readonly StackPanel _settings = Kit.Column(6);
    private SpinoConversation? _listening;

    public override string Id => "spino";
    public override string Title => "Spino";
    public override string Icon => Icons.Mic;

    internal SpinoData Data => _data ??= new SpinoData(SpinoData.DefaultFolder());

    /// <summary>Test seam: the data folder this page uses.</summary>
    internal void UseData(SpinoData data)
    {
        _data = data;
        if (_chatView is not null) { Refresh(); ChatsChanged?.Invoke(); }
    }

    public SpinoPage(MainWindow window, SpinoData data) : this(window) => _data = data;

    private readonly ContentControl _body = new();
    private readonly TextBlock _heading = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private Control? _chatView, _settingsView, _agentsRow;
    private string _section = "Chat";

    /// <summary>Raised when the chat list should be read again (a chat was started, renamed by its first message, or deleted).</summary>
    public event Action? ChatsChanged;

    /// <summary>Spino's chats, kept next to its contacts.</summary>
    internal SpinoChats Chats => new(Data.Folder);

    /// <summary>The chat open now.</summary>
    internal string CurrentChatId
    {
        get
        {
            var settings = Workspace.Core.Settings;
            if (!SpinoChats.IsValidId(settings.SpinoChat))
            {
                settings.SpinoChat = Chats.List().FirstOrDefault()?.Id ?? SpinoChats.NewId();
                Workspace.Core.SaveSettings(settings);
            }
            return settings.SpinoChat;
        }
    }

    private SpinoHistory CurrentHistory() =>
        SpinoHost.Conversation is { History.ChatId: { } id } conversation && id == CurrentChatId ? conversation.History : Chats.Open(CurrentChatId);

    protected override Control Build()
    {
        _chatView = BuildChat();
        // Built once: a control can sit in only one place, so the settings page is wrapped here and reused every time it opens.
        _settingsView = new ScrollViewer
        {
            // Starts at the same left edge as the title above it.
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(0, Kit.Space4, 0, Kit.Space6), Child = Kit.Column(14, _settings) },
        };
        // One row: who answers on the left and the model on the right. The switch in the sidebar already says this is Spino, so the
        // heading only shows where the page is something other than the chat.
        _agentsRow = BuildAgentsRow();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(_agentsRow);
        header.Children.Add(_heading);
        var chip = BuildModelChip();
        Grid.SetColumn(chip, 1);
        header.Children.Add(chip);
        // T-Rex's agents row, the same circles and cards: one per agent Spino can answer with; the ones it isn't using are dimmed.
        var top = header;
        // Spino speaks Egyptian Arabic first, so its side reads right to left: punctuation lands where an Arabic reader expects it,
        // and English messages still read left to right inside their own bubbles.
        var page = new DockPanel { Margin = new Thickness(24, 16, 24, 16), MaxWidth = 900, FlowDirection = FlowDirection.LeftToRight };
        DockPanel.SetDock(top, Dock.Top);
        page.Children.Add(top);
        page.Children.Add(_body);
        SpinoHost.StartedOrStopped += () => Dispatcher.UIThread.Post(() => { Attach(); RefreshSettings(); });
        Refresh();
        ShowSection(_section);
        return page;
    }

    /// <summary>The voice chat on the Spino side.</summary>
    public void ShowChat()
    {
        ShowSection("Chat");
        Attach();
    }

    /// <summary>The middle of the Spino side: the text chat, the voice chat and the settings. Contacts, routines and tasks open in their own windows.</summary>
    internal IReadOnlyList<string> Sections => ["Chat", "Voice chat", "Settings"];

    /// <summary>The section in the middle of the Spino side ("المحادثة" or "الإعدادات").</summary>
    internal string CurrentSection => _section;

    /// <summary>Shows one section in the middle by its name.</summary>
    internal void ShowSection(string name)
    {
        if (name is "Chat" or "Settings" or "Voice chat")
        {
            // Leaving the voice chat ends it: the microphone is released and nothing keeps listening in the background.
            // Leaving the voice chat's screen never ends it: it keeps listening, and the orb stands for it until it's back.
            SpinoHost.VoiceScreenShown = name == "Voice chat";
            _section = name;
            _heading.Text = name == "Settings" ? "Spino settings" : name == "Voice chat" ? "Voice chat" : "Spino";
            _heading.IsVisible = name != "Chat";
            if (_agentsRow is not null) _agentsRow.IsVisible = name == "Chat";
            _modelChip.IsVisible = name != "Settings";
            _body.Content = name == "Settings" ? _settingsView : name == "Voice chat" ? VoiceView : _chatView;
            if (name == "Voice chat") UpdateVoice();
            if (name == "Settings") RefreshSettings();
            SectionChanged?.Invoke();
            return;
        }
    }

    /// <summary>Raised when the middle switches between the chat and the settings.</summary>
    public event Action? SectionChanged;

    public override void OnShown() { Refresh(); Attach(); RefreshAgentCircles(); }

    public void Refresh()
    {
        RefreshSettings();
        LoadHistory();
    }

    // ── voice chat ──────────────────────────────────────────────────────

    /// <summary>
    /// The text chat: Spino's answers in writing, fast, without speaking. Its box is T-Rex's own composer (the same box, +, microphone
    /// for dictation and Send); the only thing added is the voice chat button beside the microphone, which opens the voice chat screen.
    /// </summary>
    private Control BuildChat()
    {
        _chatScroll.Content = _chat;
        _chatInput.Classes.Add("bare");
        _chatInput.AcceptsReturn = true;
        _chatInput.TextWrapping = TextWrapping.Wrap;
        _chatInput.MinHeight = 44;
        _chatInput.MaxHeight = 220;
        _chatInput.MinWidth = 0;
        _chatInput.PlaceholderText = "Message Spino...";
        _chatInput.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && !e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift))
            {
                e.Handled = true;
                if (_dictation is { IsDictating: true } strip) _ = strip.FinishAsync().ContinueWith(_ => Dispatcher.UIThread.Post(SendTyped), TaskScheduler.Default);
                else SendTyped();
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var plus = Kit.IconButton(Icons.Plus, "More for Spino", () => { });
        plus.Classes.Add("round");
        plus.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            void Item(string header, Action click) { var item = new MenuItem { Header = header }; item.Click += (_, _) => click(); menu.Items.Add(item); }
            Item("Contacts", () => _ = OpenContactsAsync());
            Item("Routines", () => _ = OpenRoutinesAsync());
            Item("Tasks", () => _ = OpenTasksAsync());
            Item("Spino settings", () => ShowSection("Settings"));
            plus.ContextMenu = menu;
            menu.Open(plus);
        };
        var left = Kit.Row(6, plus);
        left.VerticalAlignment = VerticalAlignment.Center;

        // T-Rex's microphone and recording strip, exactly as in T-Rex's composer. The voice chat is the separate button beside it.
        _dictation = new DictationStrip(_chatInput,
            () => new System.Globalization.CultureInfo(SpinoLanguages.Culture(Workspace.Core.Settings.SpinoTalkLanguage)),
            (title, problem) => Window.Toast(title, problem, ToastKind.Error));
        _talk.Content = Kit.Icon(Icons.Wave, 16);
        _talk.Classes.Add("round");
        _talk.Click += (_, _) => OpenVoiceChat();
        AutomationProperties.SetName(_talk, "Start voice chat");
        ToolTip.SetTip(_talk, "Voice chat");
        var send = Kit.Button("", SendTyped, "primary round", Icons.Send, "Send (Enter)");
        AutomationProperties.SetName(send, "Send to Spino");
        var actions = Kit.Row(6, _talk, _dictation.Button, send);
        actions.VerticalAlignment = VerticalAlignment.Bottom;
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 0) };
        footer.Children.Add(left);
        Grid.SetColumn(actions, 1);
        footer.Children.Add(actions);
        var composer = new Border { Child = Kit.Column(2, _chatInput, _dictation.Row, footer), FlowDirection = FlowDirection.LeftToRight };
        composer.Classes.Add("composer");
        composer.PointerPressed += (_, e) => { if (e.Source is not Button) _chatInput.Focus(); };

        _pending.Res(Border.BackgroundProperty, "Surface2Brush");
        _chatState.Classes.Add("small");
        ShowTalkState();
        var bottom = Kit.Column(8, _live, BuildWorking(), _pending, composer);
        bottom.Margin = new Thickness(0, 10, 0, 0);
        var layout = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(ChatFollow);
        return layout;
    }

    private DictationStrip? _dictation;

    // ── while Spino works on a request: "Thinking… 4s" (or the step it is on) and a Stop button ──
    private readonly Border _working = new() { IsVisible = false, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(10) };
    private readonly TextBlock _workingText = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private DispatcherTimer? _workingClock;
    private DateTime _workingSince;
    private string _workingStep = "";

    private Control BuildWorking()
    {
        _working.Res(Border.BackgroundProperty, "Surface2Brush");
        var stop = Kit.Button("Stop", () => SpinoHost.Conversation?.Hush(), "subtle", Icons.Stop);
        AutomationProperties.SetName(stop, "Stop Spino");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        row.Children.Add(_workingText);
        Grid.SetColumn(stop, 1);
        row.Children.Add(stop);
        _working.Child = row;
        AutomationProperties.SetName(_working, "Spino is working");
        return _working;
    }

    /// <summary>Shows the working line while a request runs, with the seconds so far, and hides it when Spino is done.</summary>
    private void ShowWorking()
    {
        var thinking = SpinoHost.Conversation?.Activity == SpinoActivity.Thinking;
        if (thinking && !_working.IsVisible)
        {
            _workingSince = DateTime.UtcNow;
            _workingStep = "";
            _workingClock ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => TickWorking());
            _workingClock.Start();
        }
        else if (!thinking) _workingClock?.Stop();
        _working.IsVisible = thinking;
        // Stopped before an answer: nothing half-written stays on the page.
        if (!thinking && SpinoHost.Conversation?.Activity != SpinoActivity.Speaking) EndLiveAnswer();
        TickWorking();
    }

    private void TickWorking()
    {
        var seconds = (int)(DateTime.UtcNow - _workingSince).TotalSeconds;
        _workingText.Text = (_workingStep.Length > 0 ? _workingStep : "Thinking") + "… " + seconds + "s";
    }

    /// <summary>A tool's name as words for the working line ("open_app" → "Opening an app").</summary>
    internal static string StepName(string tool) => tool switch
    {
        "open_app" => "Opening an app",
        "open_url" => "Opening a page",
        "screen_state" or "window_controls" or "read_screen_text" => "Looking at the screen",
        "mouse_click" or "click_control" => "Clicking",
        "type_text" or "press_keys" => "Typing",
        "set_control" or "computer_setting" => "Setting a value",
        "draw_strokes" or "draw_picture" => "Drawing",
        "focus_app" or "window_size" => "Arranging the window",
        "whatsapp_draft" => "Writing the message",
        "whatsapp_read" => "Reading the chat",
        "form_fields" => "Reading the form",
        "fill_form" => "Filling the form",
        "project_search" or "project_read" or "project_files" or "project_context" => "Looking in your files",
        "video_trim" => "Cutting the video",
        "picture_edit" => "Editing the picture",
        "run_command" => "Running a command",
        "write_file" or "read_file" => "Working on the file",
        _ => "Working (" + tool.Replace('_', ' ') + ")",
    };
    private string _keyProvider = "groq";

    /// <summary>Starts a new chat: the next message starts its file, and Spino forgets the talk of the previous one.</summary>
    internal void NewChat()
    {
        var settings = Workspace.Core.Settings;
        settings.SpinoChat = SpinoChats.NewId();
        Workspace.Core.SaveSettings(settings);
        SpinoHost.Conversation?.UseChat(Chats.Open(settings.SpinoChat));
        ShowSection("Chat");
        LoadHistory();
        ChatsChanged?.Invoke();
        _chatInput.Focus();
    }

    /// <summary>Opens one of the saved chats.</summary>
    internal void OpenChat(string id)
    {
        if (!SpinoChats.IsValidId(id)) return;
        var settings = Workspace.Core.Settings;
        settings.SpinoChat = id;
        Workspace.Core.SaveSettings(settings);
        SpinoHost.Conversation?.UseChat(Chats.Open(id));
        ShowSection("Chat");
        LoadHistory();
        ChatsChanged?.Invoke();
    }

    /// <summary>Deletes a saved chat; when it was open, a new one takes its place.</summary>
    internal void DeleteChat(string id)
    {
        try { Chats.Delete(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Window.Toast("Couldn't delete it", ex.Message, ToastKind.Error); return; }
        if (id == Workspace.Core.Settings.SpinoChat) NewChat();
        else ChatsChanged?.Invoke();
    }

    /// <summary>Opens the voice chat screen and starts listening until the person ends it.</summary>
    internal void OpenVoiceChat()
    {
        if (!Workspace.Core.Settings.SpinoEnabled)
        {
            Workspace.Core.Settings.SpinoEnabled = true;
            Workspace.Core.SaveSettings(Workspace.Core.Settings);
        }
        SpinoHost.Start(Workspace.Core);
        Attach();
        // The voice chat belongs to this chat: it shows (and remembers) this chat's own lines, and a new chat starts clean.
        if (SpinoHost.Conversation?.Mode != SpinoMode.Conversation) ShowChatInVoice(LoadedEntries());
        ShowSection("Voice chat");
        if (SpinoHost.Conversation is { } conversation && conversation.Mode != SpinoMode.Conversation) conversation.Start(SpinoMode.Conversation);
        ShowTalkState();
    }

    /// <summary>Ends the voice chat and goes back to the text chat, where everything said stays.</summary>
    internal void EndVoiceChat()
    {
        SpinoHost.Conversation?.End();
        ShowSection("Chat");
    }

    private void SendTyped()
    {
        var text = (_chatInput.Text ?? "").Trim();
        if (text.Length == 0) return;
        _chatInput.Text = "";
        SpinoHost.Start(Workspace.Core);
        Attach();
        if (SpinoHost.Conversation is { } conversation) _ = Task.Run(() => conversation.SubmitTextAsync(text));
        else AddBubble(new SpinoHistoryEntry(DateTimeOffset.Now, false, SpinoLocator.InstallHint));
    }

    /// <summary>Follows the running voice loop (it is recreated when Spino is turned off and on).</summary>
    private void Attach()
    {
        var conversation = SpinoHost.Conversation;
        if (conversation is not null && conversation.History.ChatId != CurrentChatId) conversation.UseChat(Chats.Open(CurrentChatId));
        if (ReferenceEquals(conversation, _listening)) { ShowTalkState(); return; }
        _listening = conversation;
        if (conversation is null) { ShowTalkState(); return; }
        conversation.Said += entry => Dispatcher.UIThread.Post(() =>
        {
            // Only the open chat's own lines show: a line said in another chat never appears here.
            if (!ReferenceEquals(_listening, conversation) || conversation.History.ChatId != CurrentChatId) return;
            if (!entry.FromPerson) EndLiveAnswer();
            AddBubble(entry);
            if (entry.FromPerson) KeepLiveAnswerLast();
            VoiceSaid(entry);
            _live.Text = "";
            if (entry.FromPerson) ChatsChanged?.Invoke();
        });
        conversation.Saying += words => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_listening, conversation) && conversation.History.ChatId == CurrentChatId && conversation.Activity != SpinoActivity.Idle) { ShowLiveAnswer(words); VoiceAnswering(words); }
        });
        conversation.Partial += words => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) { _live.Text = words; Flow(_live); VoiceHeard(words); } });
        conversation.Level += level => _voiceLevel = Math.Max(_voiceLevel, level);
        conversation.Ignored += (_, reason) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) VoiceIgnored(reason); });
        conversation.Changed += () => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) { ShowTalkState(); ShowWorking(); RefreshAgentCirclesSoon(); } });
        conversation.Acting += (tool, _) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) _workingStep = StepName(tool); });
        conversation.Problem += problem => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) { _live.Text = problem; Flow(_live); } });
        conversation.PendingChanged += pending => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_listening, conversation)) ShowPending(pending); });
        LoadHistory();
        ShowTalkState();
    }

    /// <summary>The chat keeps its newest line in view, also while an answer is written or the words being said push it up, until the person scrolls away.</summary>
    private FollowScrollView ChatFollow => _chatFollow ??= new FollowScrollView(_chatScroll);
    private FollowScrollView? _chatFollow;

    private void ShowTalkState()
    {
        var conversation = SpinoHost.Conversation;
        _chatState.Text = conversation is null ? "Type to Spino, or press the wave button to talk."
            : conversation.Mode == SpinoMode.Wake ? "Listening after \"Spino\"..."
            : conversation.Mode == SpinoMode.Conversation ? "Voice chat is on."
            : "Type to Spino, or press the wave button to talk.";
        Flow(_chatState);
        UpdateVoice();
        // The voice chat screen goes away by itself when the voice chat ends anywhere (the floating orb, the shortcut).
        if (_section == "Voice chat" && conversation?.Mode != SpinoMode.Conversation) ShowSection("Chat");
    }

    private IReadOnlyList<SpinoHistoryEntry> LoadedEntries()
    {
        try { return CurrentHistory().Load(8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private void LoadHistory()
    {
        if (_section == "Chat") _heading.Text = "Spino";
        _chat.Children.Clear();
        _liveAnswer = null;
        var history = CurrentHistory();
        IReadOnlyList<SpinoHistoryEntry> entries;
        try { entries = history.Load(200); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { entries = []; }
        ShowChatInVoice(entries);
        if (entries.Count == 0)
            _chat.Children.Add(Kit.Text("Nothing here yet. Type a request, or press the wave button and talk.", "small"));
        foreach (var entry in entries) AddBubble(entry);
        ChatFollow.JumpToLatest();
    }

    /// <summary>The answer while it is being written; the finished one takes its place.</summary>
    private Border? _liveAnswer;

    internal void ShowLiveAnswer(string words)
    {
        if (_liveAnswer is null)
        {
            if (_chat.Children.Count == 1 && _chat.Children[0] is TextBlock) _chat.Children.Clear();
            _liveAnswer = new Border { Padding = new Thickness(2, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(_liveAnswer, "Spino is answering");
            _chat.Children.Add(_liveAnswer);
        }
        _liveAnswer.Child = Markdown.View(words, 880, text => _ = Window.CopyAsync(text));
        ChatFollow.ContentChanged();
    }

    private void EndLiveAnswer()
    {
        if (_liveAnswer is { } live) _chat.Children.Remove(live);
        _liveAnswer = null;
    }

    /// <summary>What the person adds while Spino works stands above the answer still being written.</summary>
    private void KeepLiveAnswerLast()
    {
        if (_liveAnswer is not { } live) return;
        _chat.Children.Remove(live);
        _chat.Children.Add(live);
    }

    internal void AddBubble(SpinoHistoryEntry entry)
    {
        if (_chat.Children.Count == 1 && _chat.Children[0] is TextBlock) _chat.Children.Clear();
        // What the person said sits in a bubble; what Spino answers is plain text on the page, like every other chat they know. The steps
        // and the times are one quiet line under the answer that opens when it is wanted.
        Border bubble;
        if (entry.FromPerson)
        {
            var text = new SelectableTextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14.5, LineHeight = 23 };
            text.Res(TextBlock.ForegroundProperty, "TextBrush");
            Flow(text);
            if (text.FlowDirection == FlowDirection.RightToLeft) text.Text = RtlText.Settle(entry.Text);
            bubble = new Border { Child = text, CornerRadius = new CornerRadius(18, 18, 5, 18), Padding = new Thickness(16, 10), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Right };
            bubble.Res(Border.BackgroundProperty, "SurfaceHoverBrush");
        }
        else
        {
            var answer = Kit.Column(6, Markdown.View(entry.Text, 880, words => _ = Window.CopyAsync(words)));
            if (StepsOf(entry) is { } steps) answer.Children.Add(steps);
            bubble = new Border { Child = answer, Padding = new Thickness(2, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        }
        AutomationProperties.SetName(bubble, (entry.FromPerson ? "You: " : "Spino: ") + entry.Text);
        _chat.Children.Add(bubble);
        // The person's own new message always comes into view; an answer does unless they are reading further up.
        if (entry.FromPerson) ChatFollow.JumpToLatest(); else ChatFollow.ContentChanged();
    }

    /// <summary>"3 steps · 2.4s", which opens to the steps in order and the exact times. Nothing for an answer that took no step and no time.</summary>
    private static Control? StepsOf(SpinoHistoryEntry entry)
    {
        var actions = entry.Actions ?? [];
        var timing = entry.Timings;
        if (actions.Count == 0 && timing is null) return null;
        var parts = new List<string>();
        if (actions.Count > 0) parts.Add(actions.Count == 1 ? "1 step" : actions.Count + " steps");
        if (timing is { TotalMs: >= 0 }) parts.Add((timing.TotalMs / 1000.0).ToString(timing.TotalMs < 10_000 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + "s");
        if (parts.Count == 0) return null;
        var body = Kit.Column(3);
        for (var index = 0; index < actions.Count; index++)
        {
            var failed = actions[index].EndsWith('×');
            var line = Kit.Text($"{index + 1}. {actions[index].TrimEnd('×', ' ')}", "caption", failed ? "WarningBrush" : "Text2Brush");
            line.TextWrapping = TextWrapping.Wrap;
            line.FlowDirection = FlowDirection.LeftToRight;
            body.Children.Add(line);
        }
        if (timing?.Line() is { Length: > 0 } exact)
        {
            var line = Kit.Text(exact, "caption", "Text3Brush");
            line.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(line);
        }
        body.IsVisible = false;
        body.Margin = new Thickness(6, 2, 0, 0);
        var chevron = Kit.Icon(Icons.Chevron, 10, "Text3Brush");
        var toggle = new Button { Content = Kit.Row(5, chevron, Kit.Text(string.Join(" · ", parts), "caption", "Text3Brush")), Padding = new Thickness(4, 1), MinHeight = 22, HorizontalAlignment = HorizontalAlignment.Left };
        toggle.Classes.Add("subtle");
        AutomationProperties.SetName(toggle, "What Spino did: " + string.Join(", ", parts));
        toggle.Click += (_, _) => { body.IsVisible = !body.IsVisible; chevron.RenderTransform = new RotateTransform(body.IsVisible ? 90 : 0); };
        return Kit.Column(0, toggle, body);
    }

    internal int BubbleCount => _chat.Children.OfType<Border>().Count();

    private void ShowPending(SpinoPendingMessage? pending)
    {
        _pending.IsVisible = pending is not null;
        if (pending is null) return;
        var send = Kit.Button("Send", () => { if (SpinoHost.Conversation is { } c) _ = Task.Run(c.ConfirmAsync); }, "primary");
        AutomationProperties.SetName(send, "Send the message");
        var cancel = Kit.Button("Cancel", () => { _pending.IsVisible = false; if (SpinoHost.Conversation is { } c) _ = Task.Run(c.CancelPendingAsync); }, "subtle");
        _pending.Child = Kit.Column(6, Kit.Text("Waiting for your OK, to " + pending.To, "small"), Kit.Text(pending.Text, "body"), Kit.Row(8, send, cancel));
    }

    private static void Flow(TextBlock block) =>
        block.FlowDirection = RtlText.IsRtl(block.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    // ── settings ────────────────────────────────────────────────────────

    private void RefreshSettings()
    {
        BuildSettings();
        // Each part's heading stands above its own card, as in T-Rex's settings.
        var grouped = Kit.Grouped(_settings.Children);
        _settings.Children.Clear();
        _settings.Children.Add(grouped);
    }

    private void BuildSettings()
    {
        _settings.Children.Clear();
        var core = Workspace.Core;
        var settings = core.Settings;
        void Save() { core.SaveSettings(settings); SpinoHost.ApplySettings(); }
        // One part that fails to build (a missing device, a broken provider) shows its problem in place; the rest of the page still opens.
        void Part(string name, Action build)
        {
            try { build(); }
            catch (Exception ex)
            {
                core.Log.Error("spino_settings_part_failed", ex, new { part = name });
                _settings.Children.Add(Kit.Badge("The \"" + name + "\" part didn't open: " + ex.Message, Tone.Warning));
            }
        }

        Part("Status", () =>
        {
            var tools = SpinoLocator.FindPython() is not null;
            var brain = SpinoBrains.Resolve(core, settings.SpinoBrain);
            var speechReady = settings.SpinoSpeechEngine != "edge"
                && SpinoProviders.Endpoint(core.Platform, settings.Providers, settings.SpinoSpeechProvider, settings.SpinoSpeechModel, true) is not null;
            _settings.Children.Add(Kit.Row(8,
                Kit.Badge(tools ? "Spino tools installed" : "Spino tools not installed", tools ? Tone.Success : Tone.Warning),
                Kit.Badge(brain.Length > 0 ? "Model: " + SpinoBrains.Describe(brain) : "No model ready", brain.Length > 0 ? Tone.Success : Tone.Warning),
                Kit.Badge(speechReady ? "Hearing: Whisper" : "Hearing: browser", speechReady ? Tone.Success : Tone.Info)));
            if (!tools) _settings.Children.Add(Kit.Text("Install T-Rex from the package, or run .\\start-trex.ps1 in the T-Rex folder.", "small"));
        });

        // ── the model
        Part("Model", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Model", "Spino calls the model you pick directly, with its own short prompt and one mode: do it now. No plan mode, no T-Rex prompts, and never another model in its place, except the backup you mark with the shield."));
            var brain = SpinoBrains.Resolve(core, settings.SpinoBrain);
            var change = Kit.Button((brain.Length > 0 ? SpinoBrains.Describe(brain) : "Choose a model") + "  ˅", () => _ = ShowModelPickerAsync(), "subtle");
            _settings.Children.Add(Kit.SettingRow("Answers with", brain.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal)
                ? "From OpenCode, through Spino's own server on this computer." : brain.Length > 0 ? "Directly from the provider, with your key." : "Install OpenCode, or add a provider key below.", change));
            var brainProvider = brain.StartsWith(SpinoBrains.Api, StringComparison.Ordinal) ? SpinoBrains.Split(brain[SpinoBrains.Api.Length..]).Item1 : "";
            if (brainProvider.Length > 0) _settings.Children.Add(KeyRow(core, brainProvider));
            // Keys for other providers, so their models show in the picker.
            var keyed = SpinoProviders.All(settings.Providers).Where(p => p.NeedsKey && p.ChatModel.Length > 0 && p.Id != brainProvider).Select(p => (p.Id, p.Name)).ToList();
            if (keyed.Count > 0)
            {
                var chosen = keyed.Any(p => p.Id == _keyProvider) ? _keyProvider : keyed[0].Id;
                _settings.Children.Add(Kit.SettingRow("Provider keys", "Add a key and that provider's models show in the model picker.",
                    Choice("Provider for a key", keyed, chosen, value => { _keyProvider = value; RefreshSettings(); })));
                _settings.Children.Add(KeyRow(core, chosen));
            }
        });

        // ── language and hearing
        Part("Language and hearing", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Language and hearing"));
            _settings.Children.Add(Kit.SettingRow("Language you speak", "Spino hears and answers in this language, so your words are never written in another one. Choose Auto if you switch languages often.",
                Choice("Talk language", SpinoLanguages.All, SpinoLanguages.Normalize(settings.SpinoTalkLanguage), value => { settings.SpinoTalkLanguage = value; Save(); })));
            _settings.Children.Add(Kit.SettingRow("Speech to text", "The browser's speech recognition is the one T-Rex's microphone uses: free, no key and no daily limit. Whisper needs a provider key and has that provider's limits.",
                Choice("Speech engine", [("browser", "Browser (same as T-Rex, free)"), ("whisper", "Whisper (needs a key)")], settings.SpinoHearing == "whisper" ? "whisper" : "browser",
                    value => { settings.SpinoHearing = value; Save(); RefreshSettings(); })));
            if (settings.SpinoHearing == "whisper")
            {
                var speechProviders = SpinoProviders.All(settings.Providers).Where(p => p.HasSpeech || p.Id == settings.SpinoSpeechProvider).Select(p => (p.Id, p.Name)).ToList();
                _settings.Children.Add(Kit.SettingRow("Whisper provider", null, Choice("Speech provider", speechProviders, settings.SpinoSpeechProvider, value =>
                {
                    settings.SpinoSpeechProvider = value;
                    settings.SpinoSpeechModel = SpinoProviders.Find(value, settings.Providers)?.SpeechModel ?? "";
                    Save();
                    RefreshSettings();
                })));
                _settings.Children.Add(KeyRow(core, settings.SpinoSpeechProvider));
                var microphones = new List<(string, string)> { ("", "Default") };
                microphones.AddRange(SpinoMic.Devices().Distinct().Select(name => (name, name)));
                _settings.Children.Add(Kit.SettingRow("Microphone", "The browser uses the microphone chosen in Windows; Whisper uses this one.",
                    Choice("Microphone", microphones, settings.SpinoMicrophone, value => { settings.SpinoMicrophone = value; Save(); })));
            }
            _settings.Children.Add(Kit.SettingRow("Background noise filter", "Higher ignores more: a fan, a TV or people talking in the room. Lower if Spino misses quiet speech.",
                Choice("Noise filter", [("off", "Off"), ("low", "Low"), ("medium", "Medium"), ("high", "High")], settings.SpinoNoiseFilter,
                    value => { settings.SpinoNoiseFilter = value; Save(); })));
            var silence = new[] { 500, 800, 1000, 1500, 2000, 3000, 4000, 5000 };
            var current = silence.OrderBy(ms => Math.Abs(ms - settings.SpinoSilenceMs)).First();
            _settings.Children.Add(Kit.SettingRow("Wait after you stop talking", "How long Spino waits for you to go on before it answers. Longer suits pauses in the middle of a sentence.",
                Choice("End of speech", silence.Select(ms => (ms.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    (ms / 1000.0).ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + " s" + (ms == 800 ? " (default)" : ""))).ToList(),
                    current.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    value => { settings.SpinoSilenceMs = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); Save(); })));
            _settings.Children.Add(Kit.SettingRow("Interrupt Spino by talking", "Talk while Spino answers and it stops to listen. Leave it off without headphones, so it never hears itself.",
                Kit.Toggle("Barge-in", settings.SpinoBargeIn, value => { settings.SpinoBargeIn = value; Save(); })));
        });

        // ── voice (kept as it was)
        Part("Voice", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Voice"));
            _settings.Children.Add(Kit.SettingRow("Speak replies", "Off: Spino still hears you, and answers in writing only.",
                Kit.Toggle("Speak replies", settings.SpinoSpeakReplies, value => { settings.SpinoSpeakReplies = value; Save(); if (!value) SpinoHost.Voice?.Hush(); })));
            var voices = new List<(string, string)> { ("", "Auto (Egyptian voice for Arabic)") };
            var voice = Choice("Voice", voices, settings.SpinoVoice, value => { settings.SpinoVoice = value; Save(); });
            if (SpinoHost.Voice is { } browser)
            {
                void Listed(IReadOnlyList<SpinoVoiceInfo> list) => Dispatcher.UIThread.Post(() =>
                {
                    var items = new List<(string, string)> { ("", "Auto (Egyptian voice for Arabic)") };
                    items.AddRange(list.Where(v => v.Lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase) || v.Lang.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(v => v.Lang.StartsWith("ar-EG", StringComparison.OrdinalIgnoreCase)).Select(v => (v.Name, v.Name + " (" + v.Lang + ")")));
                    FillChoice(voice, items, settings.SpinoVoice);
                    browser.Voices -= Listed;
                });
                browser.Voices += Listed;
                browser.ListVoices();
            }
            var test = Kit.Button("Listen", () => SpinoHost.Voice?.Say("أهلاً، أنا Spinosaur، ممكن تناديني Spino.", true), "subtle", Icons.Play);
            _settings.Children.Add(Kit.SettingRow("Free voice", "Windows and Edge voices. If you pick a voice with a key below, this one stays as its backup.", Kit.Row(8, voice, test)));
            _settings.Children.Add(SpeakersSection(core));
        });

        // ── running
        Part("Running", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Running"));
            _settings.Children.Add(Kit.SettingRow("Run Spino with T-Rex", "The floating orb and the Ctrl+Alt+Space shortcut.", Kit.Toggle("Spino on", settings.SpinoEnabled, enabled =>
            {
                settings.SpinoEnabled = enabled;
                Save();
                if (enabled) SpinoHost.Start(core); else SpinoHost.Stop();
            })));
            _settings.Children.Add(Kit.SettingRow("How Spino works", "Fastest: behind the scenes, with the mouse only where it is needed. Watch: it clicks, types and draws in front of you, which is slower.",
                Choice("How Spino works", [("fast", "Fastest"), ("hand", "Watch it use the mouse and keyboard")], settings.SpinoByHand ? "hand" : "fast", value =>
                {
                    settings.SpinoByHand = value == "hand";
                    Save();
                    try { SpinoWorkStyle.Set(settings.SpinoByHand); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { core.Log.Error("spino_work_style_failed", ex); }
                })));
            var revit = new SpinoRevit(core.AutodeskBridge.Detect);
            if (revit.Installed().Count > 0)
                _settings.Children.Add(Kit.SettingRow("Build in Revit directly", "A small helper made on this computer lets Spino build inside Revit at once, without the mouse. "
                    + "It loads the next time Revit starts; Revit asks about it once, choose Always Load.", Kit.Toggle("Revit helper", revit.IsSetUp(), on =>
                    {
                        try
                        {
                            if (!on) revit.Remove();
                            else if (revit.SetUp() is { } problem) Window.Toast("Revit's helper wasn't set up", problem, ToastKind.Error);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Window.Toast("That did not work", ex.Message, ToastKind.Error); }
                    })));
            _settings.Children.Add(Kit.SettingRow("Show what Spino does", "Spino's orange pointer shows where it clicks or draws.", Kit.Toggle("Show actions", settings.SpinoShowActions, value => { settings.SpinoShowActions = value; Save(); })));
        });

        Part("Wake word", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Wake word \"Spino\"", "Like Alexa: say \"Spino\", hear a chime, ask; it acts, answers, waits a few seconds for another request, then stops by itself."));
            _settings.Children.Add(Kit.SettingRow("Turn on", "On this computer only, offline; your voice isn't sent anywhere."
               ,
                Kit.Toggle("Wake word", settings.SpinoWakeWord, enabled => { settings.SpinoWakeWord = enabled; Save(); SpinoHost.RestartWakeWord(); RefreshSettings(); })));
            if (settings.SpinoWakeWord)
            {
                _settings.Children.Add(Kit.SettingRow("Sensitivity", null, Choice("Wake word sensitivity",
                    [("0.3", "Calm (fewer mistakes)"), ("0.5", "Normal"), ("0.75", "Sensitive (wakes easily)")],
                    Nearest(settings.SpinoWakeSensitivity, [0.3, 0.5, 0.75]).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    value => { settings.SpinoWakeSensitivity = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture); Save(); SpinoHost.RestartWakeWord(); })));
                if (SpinoHost.Wake is { LastProblem.Length: > 0 } wake) _settings.Children.Add(Kit.Badge(wake.LastProblem, Tone.Warning));
            }
            _settings.Children.Add(Kit.SettingRow("Wait for another request", "After answering \"Spino\". Zero stops right away.",
                Choice("Follow-up", [("0", "Stop right away"), ("4", "4 seconds"), ("6", "6 seconds"), ("10", "10 seconds")], settings.SpinoFollowUpSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    value => { settings.SpinoFollowUpSeconds = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); Save(); })));
        });

        Part("Check", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("If something is wrong"));
            _settings.Children.Add(CheckSpino(core));
        });

        // ── other apps
        Part("Other apps", () =>
        {
            _settings.Children.Add(Kit.SectionHeader("Spino in other apps", "Claude Desktop, Cursor and Codex can use Spino's tools."));
            if (SpinoLocator.FindPython() is not null) _settings.Children.Add(RegisterApps(core));
        });
    }

    private static double Nearest(double value, double[] options) => options.OrderBy(option => Math.Abs(option - value)).First();

    /// <summary>The key for a provider: typed into a password box and kept in Windows' protected store, never in settings.</summary>
    private Control KeyRow(TrexCore core, string providerId)
    {
        if (SpinoProviders.Find(providerId, core.Settings.Providers) is not { } provider || !provider.NeedsKey) return new Panel();
        var saved = SpinoProviders.Key(core.Platform, provider.Id) is not null;
        var box = new TextBox { PasswordChar = '•', PlaceholderText = saved ? "Key saved. Type a new one to replace it" : "Paste the key here", MinWidth = 260 };
        AutomationProperties.SetName(box, provider.Name + " key");
        var save = Kit.Button("Save", () =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            SpinoProviders.SaveKey(core.Platform, provider.Id, box.Text!);
            box.Text = "";
            Window.Toast("Saved", "Key for " + provider.Name + " was saved on this computer only.", ToastKind.Success);
            RefreshSettings();
        }, "primary");
        AutomationProperties.SetName(save, "Save " + provider.Name + " key");
        var get = Kit.Button("Get a key", () => core.Platform.OpenUrl(new Uri(provider.KeyPage)), "subtle", Icons.External);
        return Kit.SettingRow("Key for " + provider.Name, saved ? "Kept safely in Windows." : "Needed for this provider's models.", Kit.Row(8, box, save, get));
    }

    private static ComboBox Choice(string name, IReadOnlyList<(string Value, string Label)> items, string current, Action<string> changed)
    {
        var box = new ComboBox { MinWidth = 240 };
        AutomationProperties.SetName(box, name);
        FillChoice(box, items, current);
        box.SelectionChanged += (_, _) =>
        {
            if (box.Tag is not IReadOnlyList<(string Value, string Label)> list || box.SelectedIndex < 0 || box.SelectedIndex >= list.Count) return;
            var value = list[box.SelectedIndex].Value;
            if (box.Classes.Contains("filling") || value == (string?)box.DataContext) return;
            box.DataContext = value;
            changed(value);
        };
        return box;
    }

    private static void FillChoice(ComboBox box, IReadOnlyList<(string Value, string Label)> items, string current)
    {
        box.Classes.Add("filling");
        box.Tag = items;
        box.ItemsSource = items.Select(item => item.Label).ToList();
        var index = items.ToList().FindIndex(item => string.Equals(item.Value, current, StringComparison.OrdinalIgnoreCase));
        box.SelectedIndex = index >= 0 ? index : 0;
        box.DataContext = index >= 0 ? items[index].Value : items.Count > 0 ? items[0].Value : "";
        box.Classes.Remove("filling");
    }

    /// <summary>
    /// One press checks everything Spino needs, step by step: its tools, the way to the agent, the model and a real answer. The report names
    /// what is wrong and can be copied. It looks at the screen but presses and types nothing.
    /// </summary>
    private Control CheckSpino(TrexCore core)
    {
        var summary = Kit.Text("", "small");
        var report = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 260, IsVisible = false };
        AutomationProperties.SetName(report, "Spino check report");
        Button? check = null, copy = null;
        copy = Kit.Button("Copy report", () => _ = Window.CopyAsync(report.Text ?? ""), "subtle", Icons.Copy);
        copy.IsVisible = false;
        check = Kit.Button("Check Spino", async () =>
        {
            if (SpinoHost.Conversation is { Busy: true }) { summary.Text = "Spino is working now. Check it when it has finished."; return; }
            check!.IsEnabled = false;
            copy.IsVisible = report.IsVisible = false;
            var serving = SpinoBridge.Serving;
            summary.Text = "Checking the tools, the agent and the model. This takes up to a minute or two.";
            var text = new System.IO.StringWriter();
            var ok = false;
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                ok = await Task.Run(() => SpinoDoctor.RunAsync(core, text, null, limit.Token));
            }
            catch (OperationCanceledException) { text.WriteLine("PROBLEM It took more than five minutes."); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            { text.WriteLine("PROBLEM " + ex.Message); }
            finally { SpinoBridge.Serving = serving; }
            report.Text = Trex.Core.Runtime.Redactor.Redact(text.ToString());
            var first = report.Text.Split('\n').FirstOrDefault(line => line.StartsWith("PROBLEM ", StringComparison.Ordinal));
            summary.Text = ok ? "Everything Spino needs works." : "Found a problem: " + (first?[8..].Trim() ?? "see the report.");
            copy.IsVisible = report.IsVisible = true;
            check.IsEnabled = true;
        }, "subtle", Icons.Check);
        return Kit.Column(8, Kit.SettingRow("Check Spino", "Tests its tools, the agent and the model with one short question, and says exactly what is wrong.", Kit.Row(8, copy, check)), summary, report);
    }

    /// <summary>
    /// One press lets Claude Desktop, Cursor and Codex use Spino's tools: it runs spino-tools' own register command, which backs up
    /// each app's settings file first and changes only Spino's entry. The person presses it; nothing is registered on its own.
    /// </summary>
    private Control RegisterApps(TrexCore core)
    {
        var result = Kit.Text("", "small");
        result.IsVisible = false;
        Button? button = null;
        button = Kit.Button("Add Spino to Claude Desktop, Cursor and Codex", async () =>
        {
            if (SpinoLocator.FindPython() is not { } python) return;
            button!.IsEnabled = false;
            result.IsVisible = true;
            result.Text = "Adding...";
            var (ok, output) = await Task.Run(() => RunRegister(core.Platform, python));
            result.Text = ok ? output + "\nRestart those apps to see Spino." : "Couldn't add it: " + output;
            button.IsEnabled = true;
        }, "subtle", Icons.Plus);
        AutomationProperties.SetName(button, "Add Spino to AI apps");
        return Kit.Column(6, button, result);
    }

    private static (bool Ok, string Output) RunRegister(IPlatformService platform, string python)
    {
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(python)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            };
            foreach (var argument in new[] { "-m", "spino_tools.register", "--clients", "claude,cursor,codex" }) info.ArgumentList.Add(argument);
            info.Environment.Clear();
            foreach (var (name, value) in ChildEnvironments.Default(platform)) info.Environment[name] = value;
            using var process = System.Diagnostics.Process.Start(info);
            if (process is null) return (false, "the tool didn't start");
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); return (false, "it took too long"); }
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(line => !line.StartsWith("Restart ", StringComparison.Ordinal));
            return process.ExitCode == 0 ? (true, string.Join("\n", lines)) : (false, errors.Result.Trim());
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { return (false, ex.Message); }
    }

    private static TextBox Field(string placeholder, string name)
    {
        var box = new TextBox { PlaceholderText = placeholder, MinWidth = 260 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static List<string> Split(string? text) =>
        (text ?? "").Split([',', '،', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static Control RowWithActions(Control main, params Control[] actions)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(main);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) buttons.Children.Add(action);
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return grid;
    }

    /// <summary>A delete that asks once: the first press turns the button into "متأكد؟" for a few seconds.</summary>
    private static Button ConfirmButton(string label, string name, Action confirmed)
    {
        var armed = false;
        Button? button = null;
        button = Kit.Button(label, () =>
        {
            if (armed) { confirmed(); return; }
            armed = true;
            button!.Content = "Are you sure?";
            DispatcherTimer.RunOnce(() => { armed = false; button.Content = label; }, TimeSpan.FromSeconds(4));
        }, "subtle");
        AutomationProperties.SetName(button, name);
        return button;
    }
}
