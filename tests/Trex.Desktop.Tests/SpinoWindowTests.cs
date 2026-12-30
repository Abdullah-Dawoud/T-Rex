using Avalonia.LogicalTree;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Spino: the floating Spino window, the voice loop behind it, and its browser voice channel.</summary>
public sealed class SpinoWindowTests
{
    internal sealed class FakeTools(Func<string, string, object> answer) : ISpinoTools
    {
        public readonly List<string> Calls = [];

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(tool);
            return Task.FromResult(JsonSerializer.SerializeToElement(answer(tool, JsonSerializer.Serialize(arguments))));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal static (SpinoConversation Conversation, Trex.Core.TrexCore Core, string Home) Loop(ISpinoTools? tools)
    {
        var home = Path.Combine(Path.GetTempPath(), "spino-loop-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true;
        var conversation = new SpinoConversation(core, tools, null, new SpinoHistory(Path.Combine(home, "spino")));
        if (tools is not null) conversation.ModelForTests = new ScriptedThinker(tools);
        return (conversation, core, home);
    }

    /// <summary>
    /// A stand-in model: it picks one general tool for what was said (a message to someone, work for T-Rex, or opening something) and
    /// answers with the tool's words. Every request goes through it, as through a real model.
    /// </summary>
    internal sealed class ScriptedThinker(ISpinoTools tools) : ISpinoThinker
    {
        public string Label => "test-model";
        public Action<string, JsonElement>? ToolStarting { get; set; }
        public Action<SpinoToolRun>? ToolFinished { get; set; }

        public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
        {
            var (tool, args) = said.Contains("ابعت", StringComparison.Ordinal) ? ("whatsapp_draft", (object)new { contact = "ماما", text = said })
                : said.Contains("ارسم", StringComparison.Ordinal) ? ("draw_strokes", new { strokes = new[] { new[] { new[] { 0, 0 }, new[] { 1000, 1000 } } } })
                : ("open_app", new { name = said });
            var arguments = JsonSerializer.SerializeToElement(args);
            ToolStarting?.Invoke(tool, arguments);
            var result = await tools.CallAsync(tool, args, cancellationToken);
            var run = new SpinoToolRun(tool, arguments, result, 1);
            ToolFinished?.Invoke(run);
            var words = result.TryGetProperty("reply", out var reply) && reply.GetString() is { Length: > 0 } text ? text : "تمام";
            var handoff = result.TryGetProperty("handoff", out var handed) ? handed.GetString() ?? "" : "";
            speak?.Invoke(words);
            return new SpinoModelResult(words, [run], 1, 1, 2, handoff);
        }

        public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("model words");
    }

    /// <summary>A model in the middle of a job, which hears what the person adds.</summary>
    private sealed class WorkingThinker : ISpinoThinker
    {
        public readonly List<string> Heard = [];
        public readonly TaskCompletionSource Finish = new();
        public int Requests;
        public bool Stopped;
        public string Label => "working-model";
        public Action<string, JsonElement>? ToolStarting { get; set; }
        public Action<SpinoToolRun>? ToolFinished { get; set; }

        public bool Steer(string words) { Heard.Add(words); return true; }

        public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
        {
            Requests++;
            speak?.Invoke("On it.");
            try { await Finish.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { Stopped = true; throw; }
            speak?.Invoke("Done.");
            return new SpinoModelResult("On it. Done.", [], 1, 1, 2, "");
        }

        public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) => Task.FromResult<string?>("");
    }

    /// <summary>Tools whose folder read takes as long as the test wants.</summary>
    private sealed class SlowTools : ISpinoTools
    {
        public readonly List<string> Calls = [];
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(tool);
            return tool == "project_context" ? Wait() : Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true, sent = true }));
            async Task<JsonElement> Wait() { await Task.Delay(Timeout.Infinite, cancellationToken); return default; }
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_stop_while_a_request_is_getting_ready_ends_it_before_it_begins()
    {
        var tools = new SlowTools();
        var (conversation, _, home) = Loop(tools);
        using var _ = conversation;
        var folder = Directory.CreateDirectory(Path.Combine(home, "work")).FullName;
        conversation.UseChat(new SpinoChats(Path.Combine(home, "spino")).Open(SpinoChats.NewId()));
        var projects = new SpinoProjects(conversation.History.DataFolder);
        projects.Create("Work");
        projects.AddReference("Work", folder);
        projects.Move(conversation.History.ChatId, "Work");
        var model = new WorkingThinker();
        conversation.ModelForTests = model;
        var requests = 0;
        conversation.NewRequest = () => requests++;
        var turn = conversation.SubmitTextAsync("write it");
        for (var i = 0; i < 200 && tools.Calls.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(["project_context"], tools.Calls);
        conversation.Hush();
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, model.Requests);
        Assert.Equal(1, requests);
        Assert.Equal(SpinoActivity.Idle, conversation.Activity);
    }

    [Fact]
    public async Task A_request_in_another_chat_is_its_own_and_each_answer_stays_in_its_chat()
    {
        var (conversation, _, home) = Loop(new FakeTools((_, _) => new { ok = true }));
        using var _ = conversation;
        var model = new WorkingThinker();
        conversation.ModelForTests = model;
        var chats = new SpinoChats(Path.Combine(home, "spino"));
        var (first, second) = (chats.Open(SpinoChats.NewId()), chats.Open(SpinoChats.NewId()));
        conversation.UseChat(first);
        var turn = conversation.SubmitTextAsync("open the calculator");
        for (var i = 0; i < 200 && model.Requests == 0; i++) await Task.Delay(20);
        conversation.UseChat(second);
        var other = conversation.SubmitTextAsync("what is the time");
        for (var i = 0; i < 200 && model.Requests == 1; i++) await Task.Delay(20);
        Assert.Empty(model.Heard);
        Assert.True(model.Stopped);
        model.Finish.SetResult();
        await Task.WhenAll(turn, other).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["open the calculator"], first.Load().Where(e => e.FromPerson).Select(e => e.Text));
        Assert.Equal(["what is the time", "On it. Done."], second.Load().Select(e => e.Text));
    }

    [Fact]
    public async Task Sending_a_waiting_message_leaves_the_request_that_runs_as_it_is()
    {
        var (conversation, _, _) = Loop(new SlowTools());
        using var _ = conversation;
        var model = new WorkingThinker();
        conversation.ModelForTests = model;
        SpinoPendingMessage? shown = null;
        conversation.PendingChanged += pending => shown = pending;
        var turn = conversation.SubmitTextAsync("open Word and write a report");
        for (var i = 0; i < 200 && model.Requests == 0; i++) await Task.Delay(20);
        model.ToolFinished!(new SpinoToolRun("whatsapp_draft", default, JsonSerializer.SerializeToElement(new { ok = true, needs_confirmation = new { to = "Sara", text = "hi" } }), 0));
        Assert.Equal(new SpinoPendingMessage("Sara", "hi"), shown);
        await conversation.ConfirmAsync();
        Assert.Null(shown);
        Assert.Equal(SpinoActivity.Thinking, conversation.Activity);
        Assert.False(model.Stopped);
        model.Finish.SetResult();
        await turn;
        Assert.Equal(SpinoActivity.Idle, conversation.Activity);
    }

    [Fact]
    public async Task Words_added_while_Spino_works_join_the_running_request_and_its_answer_shows_as_it_is_written()
    {
        using var conversation = Loop(new FakeTools((_, _) => new { ok = true })).Conversation;
        var model = new WorkingThinker();
        conversation.ModelForTests = model;
        var live = new List<string>();
        conversation.Saying += live.Add;
        var turn = conversation.SubmitTextAsync("open the calculator");
        for (var i = 0; i < 200 && model.Requests == 0; i++) await Task.Delay(20);
        await conversation.SubmitTextAsync("and notepad too");
        Assert.Equal(["and notepad too"], model.Heard);
        Assert.False(model.Stopped);
        model.Finish.SetResult();
        await turn;
        Assert.Equal(1, model.Requests);
        Assert.Equal(["On it.", "On it. Done."], live);
        Assert.Equal(["open the calculator", "and notepad too"], conversation.History.Load(5).Where(e => e.FromPerson).Select(e => e.Text));
    }

    private static SpinoWindow Window(Func<string, string, object> answer, out FakeTools tools, out SpinoConversation conversation)
    {
        tools = new FakeTools(answer);
        conversation = Loop(tools).Conversation;
        return new SpinoWindow(conversation, "Ctrl+Alt+Space");
    }

    internal static async Task Pump(Func<bool> done)
    {
        for (var i = 0; i < 150 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
        Dispatcher.UIThread.RunJobs();
    }

    private static Button Named(Control root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == name && button.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task A_typed_command_shows_the_answer_and_how_long_it_took()
    {
        var window = Window((_, _) => new { ok = true, reply = "فتحتلك كروم" }, out var tools, out var conversation);
        window.Show();
        await window.SubmitAsync("افتح كروم");
        await Pump(() => window.State == SpinoState.Answered);
        Assert.Equal(SpinoState.Answered, window.State);
        // The model decided and answered: the request went to it, and its words are the reply.
        Assert.Equal("فتحتلك كروم", window.LastReply);
        Assert.Equal(["open_app"], tools.Calls);
        Assert.True(window.Expanded);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => (text.Text ?? "").Contains("test-model", StringComparison.Ordinal));
        var kept = conversation.History.Load();
        Assert.Equal(["افتح كروم", "فتحتلك كروم"], kept.Select(entry => entry.Text));
        Assert.Equal("test-model", kept[1].Timings!.Path);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Dragging_the_orb_shows_an_x_at_the_bottom_and_dropping_it_there_closes_spino()
    {
        var window = Window((_, _) => new { ok = true, reply = "" }, out _, out _);
        var dismissed = false;
        window.Dismissed = () => dismissed = true;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var screen = Assert.IsType<Avalonia.Platform.Screen>(window.Screens?.Primary, exactMatch: false);
        var area = screen.WorkingArea;
        window.DragOrbTo(new PixelPoint(area.X + 200, area.Y + 200));
        Assert.NotNull(window.TargetCentre);
        Assert.False(window.WouldClose);
        // A drop away from the X keeps Spino.
        await Pump(() => window.TargetCentre is null);
        Assert.False(dismissed);
        Assert.True(window.IsVisible);
        // Dragged onto the X and let go: Spino closes.
        window.DragOrbTo(new PixelPoint(area.X + 210, area.Y + 210));
        window.DragOrbTo(window.TargetCentre!.Value);
        Assert.True(window.WouldClose);
        await Pump(() => dismissed);
        Assert.True(dismissed);
        Assert.False(window.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_message_waits_on_a_card_and_is_sent_only_by_its_button()
    {
        var window = Window((tool, _) => tool == "spino_confirm_send" ? new { ok = true, sent = true }
            : (object)new { ok = true, reply = "الرسالة جاهزة. أبعتها؟", needs_confirmation = new { to = "ماما", text = "أنا جاي" } }, out var tools, out _);
        window.Show();
        await window.SubmitAsync("ابعت لماما إني جاي");
        await Pump(() => window.State == SpinoState.Confirming);
        Assert.Equal(SpinoState.Confirming, window.State);
        Assert.DoesNotContain("spino_confirm_send", tools.Calls);

        Named(window, "Send the message").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Pump(() => tools.Calls.Contains("spino_confirm_send") && window.State != SpinoState.Confirming);
        Assert.Contains("spino_confirm_send", tools.Calls);
        Assert.NotEqual("بعت لـماما", window.LastReply);   // never a fixed line
        window.Close();
    }

    [AvaloniaFact]
    public async Task Cancel_drops_the_message()
    {
        var window = Window((tool, _) => tool == "spino_cancel_send" ? new { ok = true, cancelled = true }
            : (object)new { ok = true, reply = "جاهزة", needs_confirmation = new { to = "ماما", text = "هاي" } }, out var tools, out var conversation);
        window.Show();
        await window.SubmitAsync("ابعت لماما هاي");
        await Pump(() => window.State == SpinoState.Confirming);
        Named(window, "Don't send").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Pump(() => conversation.Engine!.Pending is null && window.State != SpinoState.Confirming);
        Assert.Null(conversation.Engine!.Pending);
        Assert.DoesNotContain("spino_confirm_send", tools.Calls);
        Assert.Contains("spino_cancel_send", tools.Calls);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_handoff_opens_T_Rex_with_the_request()
    {
        string? handed = null;
        var window = Window((_, _) => new { ok = true, reply = "حطيت الطلب", handoff = "اعمل موقع" }, out _, out _);
        window.HandOff = text => handed = text;
        window.Show();
        await window.SubmitAsync("يا تيركس اعمل موقع");
        await Pump(() => handed is not null);
        Assert.Equal("اعمل موقع", handed);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Without_the_tools_Spino_says_how_to_install_them()
    {
        var window = new SpinoWindow(Loop(null).Conversation, "Ctrl+Alt+Space");
        window.Show();
        await window.SubmitAsync("افتح كروم");
        await Pump(() => window.LastReply.Length > 0);
        Assert.Contains(SpinoLocator.InstallHint, window.LastReply);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Spinos_own_pointer_is_told_where_the_model_acted()
    {
        var tools = new FakeTools((tool, _) => tool == "draw_strokes"
            ? new { ok = true, path = new[] { new[] { 100, 200 }, new[] { 140, 220 } }, used_your_mouse = false }
            : (object)new { ok = true });
        var (conversation, _, _) = Loop(tools);
        IReadOnlyList<(int X, int Y)>? seen = null;
        conversation.Traced += (points, _) => seen = points;
        await conversation.SubmitTextAsync("ارسم دايرة");
        Assert.Equal([(100, 200), (140, 220)], seen);
    }

    private static IReadOnlyList<(double X, double Y)> PlacesIn(object arguments) => SpinoPointer.Places(JsonSerializer.SerializeToElement(arguments));

    [Fact]
    public void Spinos_pointer_goes_where_a_step_acts_and_stays_there()
    {
        var now = DateTime.UtcNow;
        var pointer = new SpinoPointer();
        // No place yet: hidden, whatever the step, and nothing asks where the person's mouse is.
        pointer.Start("click_control", [], now);
        Assert.False(pointer.Shown);
        Assert.Null(pointer.Place);
        pointer.Finish([(100, 100)], now);
        Assert.True(pointer.Shown);
        Assert.Equal((100.0, 100.0), pointer.At(now));   // it appears there; it doesn't come from somewhere
        Assert.NotNull(pointer.PulseAt(now));

        // A step that says where it acts: the pointer sets off when it starts, and is there in under a fifth of a second.
        var next = now.AddSeconds(3);
        pointer.Start("mouse_click", PlacesIn(new { x = 500, y = -300 }), next);
        Assert.Equal((100.0, 100.0), pointer.At(next));
        var half = pointer.At(next + SpinoPointer.Glide / 2);
        Assert.InRange(half.X, 101, 499);
        Assert.InRange(SpinoPointer.Glide.TotalMilliseconds, 120, 180);
        Assert.Null(pointer.PulseAt(next));
        Assert.Equal((500.0, -300.0), pointer.At(next + SpinoPointer.Glide));
        Assert.NotNull(pointer.PulseAt(next + SpinoPointer.Glide));
        // Its answer names the same point: nothing is replayed.
        var done = next.AddMilliseconds(700);
        pointer.Finish([(500, -300)], done);
        Assert.Equal((500.0, -300.0), pointer.At(done));
        Assert.Null(pointer.PulseAt(done));
        // Typing there keeps it; reading the screen or a command has no place, and the next click finds it again.
        pointer.Start("type_text", [], done);
        Assert.True(pointer.Shown);
        pointer.Start("read_screen_text", [], done);
        pointer.Finish([], done);
        Assert.False(pointer.Shown);
        Assert.Equal((500.0, -300.0), pointer.Place);
        // The same control pressed again pulses again.
        pointer.Start("click_control", [], done.AddSeconds(1));
        pointer.Finish([(500, -300)], done.AddSeconds(1));
        Assert.NotNull(pointer.PulseAt(done.AddSeconds(1) + SpinoPointer.Glide));
    }

    [Fact]
    public void Spinos_pointer_runs_along_a_drawing_and_fades_a_second_after_the_work()
    {
        var now = DateTime.UtcNow;
        var pointer = new SpinoPointer();
        pointer.Working(true, now);
        Assert.Equal([(10.0, 20.0), (30.0, 40.0)], PlacesIn(new { from_x = 10, from_y = 20, to_x = 30, to_y = 40 }));
        Assert.Empty(PlacesIn(new { name = "Save", x = "left" }));
        pointer.Finish([(0, 0), (100, 0), (100, 100)], now);
        var end = now + SpinoPointer.PathLength(3);
        Assert.Equal((100.0, 100.0), pointer.At(end));
        var (x, y) = pointer.At(now + SpinoPointer.PathLength(3) / 2);
        Assert.InRange(x, 95, 100);
        Assert.InRange(y, 0, 5);
        Assert.Null(pointer.PulseAt(end));   // a drawing isn't a press
        Assert.InRange(SpinoPointer.PathLength(500).TotalMilliseconds, 400, 1000);

        var over = now.AddSeconds(10);
        Assert.Equal(1, pointer.Opacity(over));   // it stays while Spino works
        pointer.Working(false, over);
        Assert.Equal(1, pointer.Opacity(over.AddMilliseconds(900)));
        Assert.InRange(pointer.Opacity(over + SpinoPointer.Linger + SpinoPointer.Fade / 2), 0.3, 0.7);
        Assert.Equal(0, pointer.Opacity(over + SpinoPointer.Linger + SpinoPointer.Fade));
        // Told again that nothing runs, it doesn't come back.
        pointer.Working(false, over.AddSeconds(5));
        Assert.Equal(0, pointer.Opacity(over.AddSeconds(5)));
        Assert.NotEqual(Colors.White, SpinoOverlay.PointerColor);
    }

    [Theory]
    [InlineData(600, 500, 1.25)]
    [InlineData(400, -300, 1.0)]
    public void The_pointers_window_puts_the_tip_on_the_point_at_every_scaling(int x, int y, double scaling)
    {
        var box = SpinoOverlay.Box(new PixelPoint(x, y), scaling);
        Assert.Equal(360 * scaling, box.Width);
        Assert.Equal(new PixelPoint(x, y), box.Center);
        // It never reads where the person's mouse is.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Trex.Desktop", "Spino", "SpinoOverlay.cs"));
        Assert.DoesNotContain("GetCursorPos", source);
    }

    [AvaloniaFact]
    public async Task Woken_with_no_way_to_hear_it_says_so_and_stays_closed()
    {
        var (conversation, _, _) = Loop(new FakeTools((_, _) => new { ok = true }));
        var window = new SpinoWindow(conversation, "Ctrl+Alt+Space");
        window.Show();
        Assert.False(window.Expanded);
        window.OnShortcut();
        await Pump(() => window.State == SpinoState.Problem);
        // The problem is written next to the orb; the panel only opens when the person clicks the orb.
        Assert.False(window.Expanded);
        Assert.NotEqual("", window.CaptionText);
        Assert.Equal(SpinoState.Problem, window.State);
        Assert.Equal(SpinoMode.Off, conversation.Mode);
        window.Close();
    }

    [AvaloniaFact]
    public void The_window_floats_without_decorations_or_a_taskbar_entry()
    {
        var window = new SpinoWindow(null, "Ctrl+Alt+Space");
        Assert.True(window.Topmost);
        Assert.False(window.ShowInTaskbar);
        Assert.False(window.ShowActivated);
        Assert.Equal(WindowDecorations.None, window.WindowDecorations);
    }

    [AvaloniaFact]
    public void The_microphone_sits_in_the_exact_centre_of_the_orb()
    {
        var orb = SpinoWindow.OrbShape(58);
        var box = Assert.IsType<Viewbox>(orb.Child);
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Center, box.HorizontalAlignment);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, box.VerticalAlignment);
        Assert.Equal(box.Width, box.Height);
        var canvas = Assert.IsType<Canvas>(box.Child);
        Assert.Equal(24, canvas.Width);   // the icon's own square, so its drawing is centred as designed
        Assert.Equal(24, canvas.Height);
        var host = new Window { Content = orb, SizeToContent = SizeToContent.WidthAndHeight };
        host.Show();
        var middle = box.TranslatePoint(new Avalonia.Point(box.Bounds.Width / 2, box.Bounds.Height / 2), orb)!.Value;
        Assert.InRange(middle.X, 28, 30);  // the orb is 58 wide: its centre is 29, give or take layout rounding
        Assert.InRange(middle.Y, 28, 30);
        host.Close();
    }

    [Fact]
    public void The_ring_says_what_spino_is_doing()
    {
        Assert.StartsWith("Drawing", SpinoOverlay.Caption("draw_strokes", ""));
        Assert.Equal("بيدوس على Save", SpinoOverlay.Caption("click_control", "Save", arabic: true));
        Assert.True(SpinoOverlay.ShowsFor("click_control"));
        Assert.True(SpinoOverlay.ShowsFor("open_url"));
        Assert.True(SpinoOverlay.ShowsFor("screen_state"));
        Assert.False(SpinoOverlay.ShowsFor("planner_add"));
        Assert.False(SpinoOverlay.ShowsFor("routine_save"));
    }
}

public sealed class SpinoVoiceTests
{
    [Fact]
    public async Task The_page_reports_words_and_receives_commands_at_once()
    {
        string? url = null;
        SpinoVoice.OpenWindow = address => url = address;
        try
        {
            using var voice = new SpinoVoice(Path.Combine(Path.GetTempPath(), "spino-voice-" + Guid.NewGuid().ToString("N")), "ar-EG");
            var heard = new TaskCompletionSource<string>();
            var ready = new TaskCompletionSource();
            voice.Heard += words => heard.TrySetResult(words);
            voice.Ready += () => ready.TrySetResult();
            voice.Start();
            Assert.NotNull(url);
            Assert.StartsWith("http://127.0.0.1:", url);
            using var http = new HttpClient();

            var page = await http.GetStringAsync(url);
            Assert.Contains("SpeechRecognition", page);
            Assert.Contains("speechSynthesis", page);

            await http.PostAsync(url + "r", new StringContent(""));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(voice.IsReady);

            var waiting = http.GetStringAsync(url + "w");
            await Task.Delay(100);
            voice.Listen();
            voice.Say("أهلاً", arabic: true);
            // The page asks again right after each answer, so commands sent together may come in one answer or two.
            var commands = JsonDocument.Parse(await waiting.WaitAsync(TimeSpan.FromSeconds(5))).RootElement.EnumerateArray().Select(c => c.Clone()).ToList();
            if (commands.Count < 2)
                commands.AddRange(JsonDocument.Parse(await http.GetStringAsync(url + "w").WaitAsync(TimeSpan.FromSeconds(5))).RootElement.EnumerateArray().Select(c => c.Clone()));
            Assert.Equal("listen", commands[0].GetProperty("op").GetString());
            Assert.Equal("ar-EG", commands[0].GetProperty("lang").GetString());
            Assert.Equal("say", commands[1].GetProperty("op").GetString());
            Assert.Equal("أهلاً", commands[1].GetProperty("text").GetString());

            await http.PostAsync(url + "f", new StringContent("افتح كروم", Encoding.UTF8));
            Assert.Equal("افتح كروم", await heard.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { SpinoVoice.OpenWindow = null; }
    }

    [Fact]
    public void Only_a_guessed_path_reaches_the_page()
    {
        string? url = null;
        SpinoVoice.OpenWindow = address => url = address;
        try
        {
            using var voice = new SpinoVoice(Path.GetTempPath(), "en-US");
            voice.Start();
            var token = new Uri(url!).AbsolutePath.Trim('/');
            Assert.Equal(24, token.Length);
        }
        finally { SpinoVoice.OpenWindow = null; }
    }

    [Fact]
    public void The_browser_runs_in_its_own_profile_off_screen_and_may_speak_without_a_click()
    {
        var arguments = SpinoVoice.BrowserArguments("http://127.0.0.1:1/x/", "/profile");
        Assert.Contains("--app=http://127.0.0.1:1/x/", arguments);
        Assert.Contains("--user-data-dir=/profile", arguments);
        Assert.Contains("--autoplay-policy=no-user-gesture-required", arguments);
        Assert.Contains("--window-position=-32000,-32000", arguments);
    }
}

public sealed class SpinoPageTests
{
    internal static (SpinoPage Page, MainWindow Main, Workspace Workspace, Trex.Core.TrexCore Core, string Home, SpinoData Data) OpenSpinoSide()
    {
        var home = Path.Combine(Path.GetTempPath(), "spino-page-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true;
        core.Settings.SpinoEnabled = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1400, Height = 900 };
        var page = main.Page<SpinoPage>("spino");
        var data = new SpinoData(Path.Combine(home, "spino-data"));
        page.UseData(data);
        main.Show();
        main.ShowFace(true);
        Dispatcher.UIThread.RunJobs();
        return (page, main, workspace, core, home, data);
    }

    internal static T Named<T>(MainWindow main, string name) where T : Control
    {
        Dispatcher.UIThread.RunJobs();
        return Assert.Single(main.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetName(control) == name);
    }

    internal static void Press(MainWindow main, string name) =>
        Named<Button>(main, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void The_agents_card_has_the_route_and_the_tokens_used_like_t_rex()
    {
        var (page, main, workspace, core, _, _) = OpenSpinoSide();
        try
        {
            var model = "card-test-" + Guid.NewGuid().ToString("N")[..8];
            core.Settings.SpinoBrain = "api:groq|" + model;
            SpinoUsage.Add(model, 900, 40);
            var lines = page.UsageLines();
            Assert.Contains(lines, line => line.StartsWith("Direct API", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.StartsWith("Today: 1 answers · in 900 · out 40", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task A_page_the_person_asks_for_opens_in_the_one_side_panel_beside_spino()
    {
        var (_, main, workspace, _, _, _) = OpenSpinoSide();
        try
        {
            Assert.False(main.PanelOpen);
            var panel = new SpinoSidePanel(() => main);
            Assert.True(panel.Available);
            Assert.DoesNotContain("Refused", await panel.OpenAsync(new Uri("https://example.com/jobs"), CancellationToken.None));
            Assert.True(main.PanelOpen);
            Assert.Equal("https://example.com/jobs", main.WorkspacePanel.ActiveBrowser()!.Current!.AbsoluteUri);

            // T-Rex's side keeps its own pages; coming back to Spino brings the page back.
            main.ShowFace(false);
            Assert.Empty(main.WorkspacePanel.BrowserPages());
            main.ShowFace(true);
            Assert.True(main.PanelOpen);
            Assert.Equal("https://example.com/jobs", Assert.Single(main.WorkspacePanel.BrowserPages()).AbsoluteUri);
            Assert.Single(main.GetVisualDescendants().OfType<WorkspacePanel>());
            main.SetPanelOpen(false);
            Assert.False(main.PanelOpen);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Contacts_routines_and_tasks_open_in_their_own_windows_from_the_sidebar()
    {
        var (page, main, workspace, _, _, data) = OpenSpinoSide();
        try
        {
            Assert.Equal(["Chat", "Voice chat", "Settings"], page.Sections);

            Press(main, "Contacts");
            Assert.Equal("Contacts", page.OpenExtra);
            Assert.True(main.Dialogs.IsOpen);
            Named<TextBox>(main, "Contact name").Text = "Test Mother";
            Named<TextBox>(main, "Nicknames").Text = "ماما، أم أحمد";
            Named<TextBox>(main, "WhatsApp username").Text = "@testmother";
            Press(main, "Save contact");
            var contact = Assert.Single(data.Contacts());
            Assert.Equal(["ماما", "أم أحمد"], contact.Aliases);
            Assert.Empty(contact.WhatsApp);                      // a username is enough, no number needed
            Assert.Equal(["testmother"], contact.Usernames);
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Test Mother");
            main.Dialogs.Close(0);

            Press(main, "Tasks");
            Named<TextBox>(main, "New task").Text = "اشتري عيش";
            Press(main, "Add task");
            Assert.Equal("اشتري عيش", Assert.Single(data.Tasks()).Text);
            Press(main, "Move to tomorrow: اشتري عيش");
            Assert.Equal(DateOnly.FromDateTime(DateTime.Now).AddDays(1).ToString("yyyy-MM-dd"), Assert.Single(data.Tasks()).ScheduledDate);
            main.Dialogs.Close(0);

            Press(main, "Routines");
            Named<TextBox>(main, "Routine name").Text = "الصبح";
            Named<TextBox>(main, "Routine steps").Text = "افتح كروم\nابعت لماما صباح الخير";
            Press(main, "Save routine");
            Assert.Equal(["افتح كروم", "ابعت لماما صباح الخير"], Assert.Single(data.Routines()).Steps);
            Assert.True(Named<Button>(main, "Run routine").IsEnabled);
            main.Dialogs.Close(0);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_bad_number_is_not_saved()
    {
        var (page, main, workspace, _, _, data) = OpenSpinoSide();
        try
        {
            _ = page.OpenContactsAsync();
            Named<TextBox>(main, "Contact name").Text = "X";
            Named<TextBox>(main, "WhatsApp number").Text = "call me";
            Press(main, "Save contact");
            Assert.Empty(data.Contacts());
            main.Dialogs.Close(0);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Spinos_box_is_T_Rexs_box_with_a_voice_chat_button_and_typing_is_answered_in_writing()
    {
        var (page, main, workspace, _, _, _) = OpenSpinoSide();
        try
        {
            page.ShowChat();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(main.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("composer") && border.IsEffectivelyVisible);
            Named<Button>(main, "Start voice chat");
            Named<Button>(main, "Send to Spino");
            Assert.Equal("Message Spino...", Named<TextBox>(main, "Message Spino").PlaceholderText);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}

public sealed class SpinoFaceTests
{
    [AvaloniaFact]
    public void The_switch_at_the_top_of_the_sidebar_moves_between_T_Rex_and_Spino()
    {
        var (_, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            Assert.True(main.SpinoShown);
            Assert.Equal("Spino", main.BrandName);
            var buttons = main.FaceButtons;
            Assert.Equal(["Spino", "T-Rex"], buttons.Select(b => AutomationProperties.GetName(b)));
            Assert.True(buttons[0].Classes.Contains("active"));
            Assert.Contains(main.GetVisualDescendants().OfType<BrandMark>(), mark => mark.IsSpino && mark.IsEffectivelyVisible);
            // The Spino side has its own sidebar, with contacts, routines and tasks; the right panel stays T-Rex's.
            Assert.NotNull(main.SpinoSidebar);
            foreach (var name in new[] { "Contacts", "Routines", "Tasks", "New Spino chat", "Spino settings" })
                SpinoPageTests.Named<Button>(main, name);
            // The voice chat opens only from its button beside the microphone, not from the sidebar.
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Open voice chat");
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Current project" && b.IsEffectivelyVisible);

            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(main.SpinoShown);
            Assert.Equal(Trex.Core.TrexInfo.DisplayName, main.BrandName);
            Assert.True(buttons[1].Classes.Contains("active"));
            // T-Rex's side has no Spino entry and no voice chat in its sidebar; its workspace panel is where it always is, opened or
            // closed as the person left it (Spino no longer moves it or opens it).
            Assert.DoesNotContain("spino", MainWindow.PrimaryNavigation);
            Assert.Single(main.GetVisualDescendants().OfType<WorkspacePanel>());

            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(main.SpinoShown);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaTheory]
    [InlineData("home")]
    [InlineData("skills")]
    public void Back_to_T_Rex_in_Settings_never_goes_to_Spino(string page)
    {
        var (_, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
        try
        {
            main.Navigate(page);
            main.Navigate("settings");
            Click(main.FaceButtons[0]);
            Assert.True(main.SpinoShown);
            Click(main.FaceButtons[1]);
            Assert.Equal("settings", workspace.State.LastPage);   // T-Rex's side as it was left
            Click(SpinoPageTests.Named<Button>(main, "Back to T-Rex"));
            Assert.Equal(page, workspace.State.LastPage);
            // From then on the switch goes there too, not to Settings again.
            Click(main.FaceButtons[0]);
            Click(main.FaceButtons[1]);
            Assert.Equal(page, workspace.State.LastPage);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Chats_go_into_folders_with_references_and_spino_reads_the_folder_first()
    {
        var (page, main, workspace, _, home, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            var chat = page.CurrentChatId;
            page.Chats.Open(chat).Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "قدّم على وظيفة"));
            var cv = Path.Combine(home, "cv.docx");
            File.WriteAllText(cv, "x");
            page.CreateFolder("Applications", chat);
            page.AddReference("Applications", cv);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["Applications"], main.SpinoSidebar!.FolderNames);
            var folder = Assert.Single(page.Projects.List());
            Assert.Equal([chat], folder.Chats);
            Assert.Equal([Path.GetFullPath(cv)], folder.References);
            // The chat shows under its folder, not again in the loose chats.
            Assert.Equal(["قدّم على وظيفة"], main.SpinoSidebar.Titles);
            Assert.Contains("project_search", SpinoProjects.Note(folder));
            Assert.Contains(cv, SpinoProjects.Note(folder));

            // Each folder and reference has its options in sight; the button opens the same menu as a right click.
            var row = SpinoPageTests.Named<Button>(main, "Folder Applications");
            var options = SpinoPageTests.Named<Button>(main, "Options for folder Applications");
            Assert.Equal(1, options.Opacity);   // always in sight on a folder, without a right click
            Assert.Equal(["New chat in this folder", "Rename…", "Add files…", "Add a folder…", "Delete folder (chats stay)"], row.ContextMenu!.Items.Cast<MenuItem>().Select(item => (string)item.Header!));
            options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(row.ContextMenu.IsOpen);
            row.ContextMenu.Close();
            Assert.Equal(["Applications"], main.SpinoSidebar.FolderNames);
            var reference = SpinoPageTests.Named<Button>(main, "Reference cv.docx");
            Assert.Equal(["Open", "Remove"], reference.ContextMenu!.Items.Cast<MenuItem>().Select(item => (string)item.Header!));
            Assert.Equal(0, SpinoPageTests.Named<Button>(main, "Options for cv.docx").Opacity);

            page.RenameFolder("Applications", "Job hunt");
            Assert.Equal(["Job hunt"], main.SpinoSidebar.FolderNames);
            Assert.Equal([chat], page.Projects.Get("Job hunt")!.Chats);
            page.RenameFolder("Job hunt", "Applications");

            page.MoveChat(chat, null);
            Assert.Empty(page.Projects.ForChat(chat)?.Chats ?? []);
            page.DeleteFolder("Applications");
            Assert.Empty(page.Projects.List());
            Assert.Single(page.Chats.List());   // deleting a folder keeps its chats
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Spino_keeps_its_own_chats_in_the_sidebar()
    {
        var (page, main, workspace, core, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            var first = page.CurrentChatId;
            page.Chats.Open(first).Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "افتح البينت وارسم دايرة"));
            page.Chats.Open(first).Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "رسمت دايرة"));
            page.NewChat();
            var second = page.CurrentChatId;
            Assert.NotEqual(first, second);
            Assert.Equal(second, core.Settings.SpinoChat);
            Assert.Equal(0, page.BubbleCount);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["New chat", "افتح البينت وارسم دايرة"], main.SpinoSidebar!.Titles);

            page.OpenChat(first);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, page.BubbleCount);
            // The empty new chat isn't kept: only chats with a message are listed.
            Assert.Equal(["افتح البينت وارسم دايرة"], main.SpinoSidebar.Titles);

            page.DeleteChat(first);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.Chats.List());
            Assert.NotEqual(first, page.CurrentChatId);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}

public sealed class SpinoTabTests
{
    private static (SpinoPage Page, MainWindow Main, Workspace Workspace, Trex.Core.TrexCore Core, string Home) Open()
    {
        var (page, main, workspace, core, home, _) = SpinoPageTests.OpenSpinoSide();
        return (page, main, workspace, core, home);
    }

    [AvaloniaFact]
    public void The_settings_show_language_model_key_voice_microphone_and_wake_word()
    {
        var (page, main, workspace, core, _) = Open();
        try
        {
            page.ShowSection("Settings");
            Dispatcher.UIThread.RunJobs();
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            foreach (var label in new[] { "Model", "Answers with", "Language and hearing", "Background noise filter", "Wait after you stop talking", "Speak replies", "Language you speak", "Speech to text", "Free voice", "Better voices (optional)", "Interrupt Spino by talking", "Wait for another request", "Running" })
                Assert.Contains(label, texts);
            Assert.Contains(texts, t => t.StartsWith("Wake word", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains("part didn't open", StringComparison.Ordinal));   // every part built
            // The whole page is in English, like T-Rex.
            Assert.DoesNotContain(texts, t => t.Any(c => c is >= '\u0600' and <= '\u06FF') && !t.Contains("Spino", StringComparison.Ordinal));
            // The language Spino hears in: Arabic with English by default, and the common languages to choose from.
            var language = SpinoPageTests.Named<ComboBox>(main, "Language you speak");
            Assert.Equal("Arabic (Egyptian) with English", language.SelectedItem);
            var names = language.ItemsSource!.Cast<string>().ToList();
            foreach (var name in new[] { "Arabic", "English", "Auto (detects the language)", "Français", "Deutsch", "Español" }) Assert.Contains(name, names);
            language.SelectedIndex = names.IndexOf("Français");
            Assert.Equal("fr", core.Settings.SpinoTalkLanguage);
            // The model is one button that opens the picker; nothing about T-Rex's agents.
            SpinoPageTests.Named<Button>(main, "Answers with");
            Assert.DoesNotContain(texts, t => t.Contains("إيجنت", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_settings_open_every_time_not_only_the_first()
    {
        var (page, main, workspace, _, _) = Open();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                page.ShowSection("Settings");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Settings", page.CurrentSection);
                Assert.Contains(main.GetVisualDescendants().OfType<ComboBox>(), box => AutomationProperties.GetName(box) == "Language you speak" && box.IsEffectivelyVisible);
                page.ShowSection("Chat");
                Dispatcher.UIThread.RunJobs();
            }
            // Through the sidebar's button too.
            SpinoPageTests.Named<Button>(main, "Spino settings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Settings", page.CurrentSection);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_model_is_chosen_from_a_chip_at_the_top_and_Spino_calls_it_directly()
    {
        var (page, main, workspace, core, _) = Open();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Choose a model", page.ModelChipText);   // nothing installed or keyed on this machine
            SpinoProviders.SaveKey(core.Platform, "groq", "gsk_test");
            Assert.Contains(page.ModelSources(), source => source.Id == "api:groq");
            var models = page.ModelsFor("api:groq");
            Assert.Equal("api:groq|openai/gpt-oss-120b", models[0].Value);
            page.ChooseModel("api:groq|llama-3.3-70b-versatile");
            Assert.Equal("api:groq|llama-3.3-70b-versatile", core.Settings.SpinoBrain);
            Assert.Equal("llama-3.3-70b-versatile", page.ModelChipText);
            // The chip sits at the top of the page, not under the message box.
            var chip = SpinoPageTests.Named<Button>(main, "Spino model");
            Assert.DoesNotContain(chip.GetVisualAncestors().OfType<Border>(), border => border.Classes.Contains("composer"));
            // T-Rex's agents row: a circle for each place Spino can answer from.
            Assert.Contains("Groq (fastest, free key) agent", page.AgentCircleNames);
            // Another one chosen: Groq's circle stays, dimmed, and its tick brings back the model Spino had from it.
            SpinoProviders.SaveKey(core.Platform, "openai", "sk_test");
            page.ChooseModel("api:openai|gpt-test");
            var circles = page.AgentCircles!;
            Assert.Equal("api:openai", (string)Assert.Single(circles.Orbs, orb => orb.Opacity == 1).Tag!);
            CheckBox Tick(string id) => ((Control)((Flyout)circles.Orbs.Single(orb => (string)orb.Tag! == id).Flyout!).Content!).GetLogicalDescendants().OfType<CheckBox>().Single();
            Assert.False(Tick("api:groq").IsChecked);
            Tick("api:groq").IsChecked = true;
            Assert.Equal("api:groq|llama-3.3-70b-versatile", core.Settings.SpinoBrain);
            Assert.True(Tick("api:groq").IsChecked);
            Assert.False(Tick("api:openai").IsChecked);
            // The one in use can't be turned off: something has to answer.
            Tick("api:groq").IsChecked = false;
            Assert.True(Tick("api:groq").IsChecked);
            Assert.Equal("api:groq|llama-3.3-70b-versatile", core.Settings.SpinoBrain);

            // The card has T-Rex's boxes, and no team roles: the role box is the backup.
            var card = (Control)((Flyout)circles.Orbs.Single(orb => (string)orb.Tag! == "api:openai").Flyout!).Content!;
            var boxes = card.GetLogicalDescendants().OfType<Button>().ToList();
            foreach (var name in new[] { "RoleButton", "UsageRing", "TuneButton" }) Assert.Single(boxes, button => button.Name == name);
            var roles = ((Control)((Flyout)boxes.Single(button => button.Name == "RoleButton").Flyout!).Content!).GetLogicalDescendants().ToList();
            Assert.DoesNotContain(roles.OfType<TextBlock>(), text => (text.Text ?? "").Contains("Leader", StringComparison.Ordinal) || (text.Text ?? "").Contains("Worker", StringComparison.Ordinal));
            roles.OfType<RadioButton>().Single(radio => AutomationProperties.GetName(radio) == "Backup").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("api:openai|gpt-test", core.Settings.SpinoBackupBrain);
            Assert.Equal("api:groq|llama-3.3-70b-versatile", core.Settings.SpinoBrain);
            Assert.Contains("\"spino_backup_brain\": \"api:openai|gpt-test\"", File.ReadAllText(core.Platform.Paths.Settings));
            // The model in use is never its own backup.
            page.SetBackup("api:groq|llama-3.3-70b-versatile");
            Assert.Equal("api:openai|gpt-test", core.Settings.SpinoBackupBrain);
            page.ChooseModel("api:openai|gpt-test");
            Assert.Equal("", core.Settings.SpinoBackupBrain);
            SpinoPageTests.Named<Button>(main, "Refresh models");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_heading_says_Spino_and_a_voice_chat_shows_only_its_own_chats_lines()
    {
        var (page, main, workspace, _, _) = Open();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.ShowChatInVoice([new SpinoHistoryEntry(DateTimeOffset.Now, true, "hello"), new SpinoHistoryEntry(DateTimeOffset.Now, false, "hi")]);
            Assert.Equal(2, page.VoiceLineCount);
            page.NewChat();
            Dispatcher.UIThread.RunJobs();
            // A new chat starts clean, voice chat included.
            Assert.Equal(0, page.VoiceLineCount);
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Spino");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void A_voice_chat_away_from_its_screen_shows_the_orb_and_never_ends_by_itself()
    {
        // T-Rex in front with the voice chat's screen open: no orb. Settings, another page or T-Rex's side: the orb stands for it.
        Assert.False(SpinoHost.OrbWanted(appInFront: true, Trex.Desktop.Spino.SpinoMode.Conversation, orbFocused: false, voiceScreenShown: true));
        Assert.True(SpinoHost.OrbWanted(appInFront: true, Trex.Desktop.Spino.SpinoMode.Conversation, orbFocused: false, voiceScreenShown: false));
        Assert.False(SpinoHost.OrbWanted(appInFront: true, Trex.Desktop.Spino.SpinoMode.Off, orbFocused: false));
        Assert.True(SpinoHost.OrbWanted(appInFront: false, Trex.Desktop.Spino.SpinoMode.Off, orbFocused: false));
        // Nothing in the page's code ends a voice chat when a section changes.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Trex.Desktop", "Pages", "SpinoPage.cs"));
        Assert.DoesNotContain("talking.Stop()", source);
    }

    [Fact]
    public void The_working_line_names_the_step_in_plain_words()
    {
        Assert.Equal("Opening an app", SpinoPage.StepName("open_app"));
        Assert.Equal("Looking at the screen", SpinoPage.StepName("screen_state"));
        Assert.Equal("Working (some tool)", SpinoPage.StepName("some_tool"));
    }

    [AvaloniaFact]
    public void A_key_is_kept_in_the_protected_store_and_never_in_the_settings_file()
    {
        var (page, main, workspace, core, home) = Open();
        try
        {
            page.ShowSection("Settings");
            var key = SpinoPageTests.Named<TextBox>(main, "Groq (fastest, free key) key");
            Assert.Equal('•', key.PasswordChar);
            key.Text = "gsk_test_123";
            SpinoPageTests.Named<Button>(main, "Save Groq (fastest, free key) key").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("gsk_test_123", SpinoProviders.Key(core.Platform, "groq"));
            core.SaveSettings(core.Settings);
            foreach (var file in Directory.EnumerateFiles(home, "*.json", SearchOption.AllDirectories))
                Assert.DoesNotContain("gsk_test_123", File.ReadAllText(file));
            Assert.NotNull(SpinoProviders.Endpoint(core.Platform, core.Settings.Providers, "groq", "", speech: true));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_paid_voice_is_added_with_its_key_in_the_protected_store_and_becomes_the_voice()
    {
        var (page, main, workspace, core, home) = Open();
        try
        {
            page.ShowSection("Settings");
            SpinoPageTests.Named<TextBox>(main, "Voice service key").Text = "xi_test_456";
            SpinoPageTests.Named<TextBox>(main, "Voice").Text = "voice123";
            SpinoPageTests.Named<Button>(main, "Add voice").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var speaker = Assert.Single(core.Settings.SpinoSpeakers);
            Assert.Equal("elevenlabs", speaker.Kind);
            Assert.Equal("voice123", speaker.Voice);
            Assert.Equal(speaker.Id, core.Settings.SpinoSpeakerActive);
            Assert.Equal("xi_test_456", new SpinoSpeakers(core.Platform).Key(speaker));
            core.SaveSettings(core.Settings);
            foreach (var file in Directory.EnumerateFiles(home, "*.json", SearchOption.AllDirectories))
                Assert.DoesNotContain("xi_test_456", File.ReadAllText(file));
            // The free voice is one click away, and the added voice can be tried and removed.
            SpinoPageTests.Named<RadioButton>(main, "Use the free voice").IsChecked = true;
            Assert.Equal("", core.Settings.SpinoSpeakerActive);
            SpinoPageTests.Named<Button>(main, "Try ElevenLabs");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_chat_shows_the_kept_conversation_with_timings()
    {
        var (page, main, workspace, _, _) = Open();
        try
        {
            var history = page.Chats.Open(page.CurrentChatId);
            history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "افتح Chrome وروح على YouTube"));
            history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "فتحت كروم، فتحت الموقع", new SpinoTimings(280, -1, 35, 330, "instant"), ["open_app", "open_url"]));
            page.Refresh();
            page.ShowChat();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, page.BubbleCount);
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains("heard 280ms · acted 35ms · total 330ms · instant, no model", texts);
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == "Start voice chat");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}

public sealed class SpinoWakeTests
{
    [Fact]
    public void The_listener_lines_become_events()
    {
        var wake = new SpinoWake();
        var woke = 0;
        var problems = new List<string>();
        var ready = false;
        wake.Woke += () => woke++;
        wake.Ready += () => ready = true;
        wake.Problem += problems.Add;
        wake.Read("READY spino, spin oh");
        wake.Read("noise from a library");
        wake.Read("WAKE");
        wake.Read("ERROR The wake word model isn't downloaded");
        Assert.True(ready);
        Assert.Equal("spino, spin oh", wake.Phrases);
        Assert.Equal(1, woke);
        Assert.Equal(["The wake word model isn't downloaded"], problems);
        Assert.Equal("The wake word model isn't downloaded", wake.LastProblem);
    }

    [Fact]
    public void The_sensitivity_is_passed_clamped_and_culture_free()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-EG");
        try
        {
            Assert.Equal(["-m", "spino_tools.wake", "--sensitivity", "0.75"], SpinoWake.Arguments(0.75));
            Assert.Equal("1", SpinoWake.Arguments(4)[^1]);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [AvaloniaFact]
    public async Task Spino_is_busy_while_it_works_so_the_wake_word_waits()
    {
        var gate = new TaskCompletionSource();
        var tools = new BlockingTools(gate.Task);
        var (conversation, _, _) = SpinoWindowTests.Loop(tools);
        var window = new SpinoWindow(conversation, "Ctrl+Alt+Space");
        window.Show();
        Assert.False(window.Busy);
        var running = window.SubmitAsync("افتح كروم");
        await SpinoWindowTests.Pump(() => conversation.Activity == SpinoActivity.Thinking);
        Assert.True(window.Busy);
        gate.SetResult();
        await running;
        await SpinoWindowTests.Pump(() => conversation.Activity == SpinoActivity.Idle);
        await Task.Delay(2100);  // and a moment after, so Spino saying its own name doesn't wake it
        Assert.False(window.Busy);
        window.Close();
    }

    private sealed class BlockingTools(Task gate) : ISpinoTools
    {
        public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            await gate;
            return JsonSerializer.SerializeToElement(new { ok = true, reply = "تمام" });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class SpinoHearingTests
{
    private sealed class FakeDictation : IDictation
    {
        public event Action<double>? Level;
        public event Action<string>? Partial;
        public event Action<string>? Final;
        public event Action<string>? Failed;
        public bool Paused { get; private set; }
        public void Start() { Level?.Invoke(0.5); Partial?.Invoke("افتح"); }
        public void Pause() => Paused = true;
        public void Resume() => Paused = false;
        public Task StopAsync() { Final?.Invoke("افتح الرسام"); return Task.CompletedTask; }
        public void Cancel() { }
        public void Dispose() { _ = Failed; }
    }

    private static async Task Pump(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static IEnumerable<Button> Buttons(MainWindow main) => main.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);

    [AvaloniaFact]
    public async Task Spinos_microphone_is_T_Rexs_microphone_with_the_same_recording_strip()
    {
        DictationFactory.Override = _ => (new FakeDictation(), "");
        var (page, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            SpinoPageTests.Press(main, "Dictate");
            await Pump(() => Buttons(main).Any(b => AutomationProperties.GetName(b) == "Finish dictation"));
            var names = Buttons(main).Select(b => AutomationProperties.GetName(b)).ToList();
            Assert.Contains("Finish dictation", names);
            Assert.Contains(Buttons(main), b => ToolTip.GetTip(b)?.ToString() == "Pause dictation");
            Assert.Contains(Buttons(main), b => ToolTip.GetTip(b)?.ToString() == "Cancel dictation: discard what was said");
            Assert.Contains("Start voice chat", names);   // the one addition beside the mic
            SpinoPageTests.Press(main, "Finish dictation");
            var box = SpinoPageTests.Named<TextBox>(main, "Message Spino");
            await Pump(() => (box.Text ?? "").Contains("افتح الرسام"));
            Assert.Equal("افتح الرسام", box.Text);
            await Pump(() => Buttons(main).Any(b => AutomationProperties.GetName(b) == "Dictate"));
            Assert.DoesNotContain("Finish dictation", Buttons(main).Select(b => AutomationProperties.GetName(b)));
        }
        finally { DictationFactory.Override = null; main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Browser_hearing_drops_background_noise_and_waits_for_the_persons_silence()
    {
        var tools = new SpinoWindowTests.FakeTools((_, _) => new { ok = true, reply = "تمام", steps = Array.Empty<object>() });
        var home = Path.Combine(Path.GetTempPath(), "spino-hear-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(home));
        core.Settings.SpinoHearing = "browser";
        core.Settings.SpinoSilenceMs = 400;
        core.Settings.SpinoSpeakReplies = false;
        SpinoVoice.OpenWindow = _ => { };
        using var voice = new SpinoVoice(Path.Combine(home, "voice"), "ar-EG");
        voice.Start();
        SpinoVoice.OpenWindow = null;
        using var conversation = new SpinoConversation(core, tools, voice, new SpinoHistory(Path.Combine(home, "spino")))
        { ModelForTests = new SpinoWindowTests.ScriptedThinker(tools) };
        conversation.Start(SpinoMode.Conversation);
        Assert.Equal(SpinoMode.Conversation, conversation.Mode);
        var ignored = new List<string>();
        conversation.Ignored += (_, reason) => ignored.Add(reason);
        // A fan: words the recognizer guessed from a quiet hum.
        conversation.OnBrowserPhrase(new SpinoPhrase("شكرا", 0.3, 0.03));
        Assert.Contains("too quiet (background noise)", ignored);
        // A real request said in two breaths is one request, sent once the person is quiet.
        conversation.OnBrowserPhrase(new SpinoPhrase("افتح", 0.9, 0.6));
        conversation.OnBrowserPhrase(new SpinoPhrase("الرسام", 0.9, 0.6));
        Assert.Empty(tools.Calls);
        await Pump(() => tools.Calls.Count > 0);
        Assert.Single(tools.Calls);
        Assert.Equal("افتح الرسام", conversation.History.Load(5).First(e => e.FromPerson).Text);
        // Stop: nothing is heard any more.
        conversation.Stop();
        conversation.OnBrowserPhrase(new SpinoPhrase("افتح كروم", 0.9, 0.6));
        await Task.Delay(600);
        Assert.Single(tools.Calls);
    }

    [AvaloniaFact]
    public void The_floating_window_is_the_voice_chat_and_its_red_button_ends_it()
    {
        var tools = new SpinoWindowTests.FakeTools((_, _) => new { ok = true, reply = "تمام", steps = Array.Empty<object>() });
        var home = Path.Combine(Path.GetTempPath(), "spino-float-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(home));
        core.Settings.SpinoHearing = "browser";
        SpinoVoice.OpenWindow = _ => { };
        using var voice = new SpinoVoice(Path.Combine(home, "voice"), "ar-EG");
        voice.Start();
        SpinoVoice.OpenWindow = null;
        using var conversation = new SpinoConversation(core, tools, voice, new SpinoHistory(Path.Combine(home, "spino")))
        { ModelForTests = new SpinoWindowTests.ScriptedThinker(tools) };
        conversation.Start(SpinoMode.Conversation);
        var window = new SpinoWindow(conversation, "Ctrl+Alt+Space");
        window.Expand();
        conversation.SetMuted(true);
        Assert.Equal(SpinoMode.Conversation, conversation.Mode);     // muting is the mute button's, never an end
        window.PressMic();
        Assert.Equal(SpinoMode.Off, conversation.Mode);              // the red button ends it, as the voice chat's End does
    }

    [AvaloniaFact]
    public void The_floating_mute_button_mutes_and_shows_it_whatever_Spino_is_doing()
    {
        var tools = new SpinoWindowTests.FakeTools((_, _) => new { ok = true, reply = "ok", steps = Array.Empty<object>() });
        var home = Path.Combine(Path.GetTempPath(), "spino-mute-" + Guid.NewGuid().ToString("N"));
        var core = new Trex.Core.TrexCore(Trex.Core.Platform.PlatformFactory.Create(home));
        core.Settings.SpinoHearing = "browser";
        SpinoVoice.OpenWindow = _ => { };
        using var voice = new SpinoVoice(Path.Combine(home, "voice"), "ar-EG");
        voice.Start();
        SpinoVoice.OpenWindow = null;
        using var conversation = new SpinoConversation(core, tools, voice, new SpinoHistory(Path.Combine(home, "spino")))
        { ModelForTests = new SpinoWindowTests.ScriptedThinker(tools) };
        var window = new SpinoWindow(conversation, "Ctrl+Alt+Space");
        window.Show();
        conversation.Start(SpinoMode.Conversation);
        Assert.Equal(SpinoMode.Conversation, conversation.Mode);
        window.Expand();
        Dispatcher.UIThread.RunJobs();
        var set = typeof(SpinoConversation).GetMethod("SetActivity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        foreach (var activity in new[] { SpinoActivity.Listening, SpinoActivity.Hearing, SpinoActivity.Thinking, SpinoActivity.Speaking })
        {
            set.Invoke(conversation, [activity]);
            Dispatcher.UIThread.RunJobs();
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Mute microphone");
            var glyph = Assert.IsType<Avalonia.Controls.Shapes.Path>(button.Content);
            var (open, colour) = (glyph.Data!.Bounds, glyph.Stroke);
            Assert.True(button.IsEffectivelyVisible);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(conversation.Muted);
            Assert.Equal("Unmute microphone", Avalonia.Automation.AutomationProperties.GetName(button));
            Assert.NotSame(colour, glyph.Stroke);                       // red and crossed out
            Assert.NotEqual(open, glyph.Data!.Bounds);
            if (activity is SpinoActivity.Listening or SpinoActivity.Hearing)
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), line => line.Text == "Microphone muted");
            Assert.NotEqual(SpinoActivity.Hearing, conversation.Activity);
            conversation.OnBrowserPhrase(new SpinoPhrase("open the painter", 0.9, 0.6));

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(conversation.Muted);
            Assert.Equal("Mute microphone", Avalonia.Automation.AutomationProperties.GetName(button));
            Assert.Same(colour, glyph.Stroke);
            Assert.Equal(open, glyph.Data!.Bounds);
        }
        Assert.Empty(tools.Calls);
        conversation.Stop();
        window.Close();
    }

    [AvaloniaFact]
    public async Task With_spoken_replies_off_Spino_answers_in_writing_only()
    {
        var tools = new SpinoWindowTests.FakeTools((_, _) => new { ok = true, reply = "فتحت الرسام", steps = Array.Empty<object>() });
        var (conversation, core, _) = SpinoWindowTests.Loop(tools);
        core.Settings.SpinoSpeakReplies = false;
        var said = new List<SpinoHistoryEntry>();
        conversation.Said += said.Add;
        await conversation.SubmitTextAsync("افتح الرسام");
        Assert.Contains(said, entry => !entry.FromPerson && entry.Text == "فتحت الرسام");   // the model's words, written
        Assert.False(conversation.Busy && conversation.Activity == SpinoActivity.Speaking);
    }

    [Fact]
    public void Spinos_answers_are_remembered_with_what_it_did()
    {
        var line = SpinoConversation.Line(new SpinoHistoryEntry(DateTimeOffset.Now, false, "رسمت الجدول", null, ["open_app: paint", "draw_strokes"]));
        Assert.Equal("رسمت الجدول\n[done: open_app: paint; draw_strokes]", line.Text);
        Assert.Equal("افتح البينت", SpinoConversation.Line(new SpinoHistoryEntry(DateTimeOffset.Now, true, "افتح البينت")).Text);
        // Filling a form shows the pointer and says so; reading the person's project files is bookkeeping and doesn't.
        Assert.True(SpinoOverlay.ShowsFor("fill_form"));
        Assert.False(SpinoOverlay.ShowsFor("project_search"));
        Assert.Equal("بيملا الفورم", SpinoOverlay.Caption("fill_form", "", arabic: true));
    }
}
