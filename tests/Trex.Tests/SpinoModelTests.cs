using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Connections;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino: Spino's fast thinking, hearing and memory, with the network and the tools faked.</summary>
public sealed class SpinoModelTests
{
    private sealed class FakeTools : ISpinoTools
    {
        public readonly List<(string Tool, string Arguments, DateTime At)> Calls = [];
        public Func<string, string, object> Answer = (_, _) => new { ok = true };

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(arguments, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            lock (Calls) Calls.Add((tool, json, DateTime.UtcNow));
            return Task.FromResult(JsonSerializer.SerializeToElement(Answer(tool, json)));
        }

        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpToolDescription>>(
        [
            new("open_app", "Open an app", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
            new("draw_strokes", "Draw strokes", """{"type":"object","title":"x","properties":{"strokes":{"type":"array"},"app":{"type":"string"}}}"""),
            new("window_controls", "List controls", """{"type":"object","properties":{}}"""),
            new("click_control", "Click a control", """{"type":"object","properties":{"name":{"type":"string"}}}"""),
            new("whatsapp_draft", "Draft a message", """{"type":"object","properties":{"contact":{"type":"string"},"text":{"type":"string"}}}"""),
            new("contact_delete", "Delete", """{"type":"object","properties":{}}""") { DeclaresDestructive = true },
            new("force_close_app", "Force close", """{"type":"object","properties":{}}"""),
        ]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Answers each chat request with the next scripted stream of SSE chunks, and records what was asked.</summary>
    private sealed class FakeModel(params string[][] rounds) : HttpMessageHandler
    {
        public readonly List<JsonObject> Requests = [];
        public readonly List<string> Paths = [];
        private int _round;
        public HttpStatusCode Status = HttpStatusCode.OK;
        /// <summary>What a busy service says to the first requests, before it answers.</summary>
        public Queue<string> Busy = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject());
            if (Busy.TryDequeue(out var wait)) return new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = wait } })) };
            if (Status != HttpStatusCode.OK) return new HttpResponseMessage(Status) { Content = new StringContent("""{"error":{"message":"bad key"}}""") };
            var chunks = rounds[Math.Min(_round++, rounds.Length - 1)];
            var sse = string.Concat(chunks.Select(chunk => "data: " + chunk + "\n\n")) + "data: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Text(string text) => JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = text } } } });

    private static string Call(int index, string name, string arguments, string id = "") =>
        JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = new[] { new { index, id = id.Length > 0 ? id : "c" + index, function = new { name, arguments } } } } } } });

    private static string Finish(string reason) => JsonSerializer.Serialize(new { choices = new[] { new { delta = new { }, finish_reason = reason } } });

    private static SpinoModel Model(FakeTools tools, FakeModel http, string model = "openai/gpt-oss-20b") =>
        new(tools, new SpinoEndpoint("groq", "Groq", "https://api.groq.com/openai/v1", model, "key-1"), http);

    [Fact]
    public async Task Actions_run_as_they_stream_and_the_model_then_sees_they_are_done()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "open_app", """{"name":"paint"}"""), Call(1, "draw_strokes", """{"strokes":[[[0,0],[1000,1000]]],"app":"paint"}"""), Text("رسمت "), Text("دايرة. "), Finish("tool_calls")],
            [Text("رسمت دايرة. "), Finish("stop")]);
        var spoken = new List<string>();
        var result = await Model(tools, http).RunAsync("افتح البينت وارسم دايرة", [], spoken.Add, default);
        Assert.Equal(["open_app", "draw_strokes"], tools.Calls.Select(c => c.Tool));
        Assert.Contains("\"strokes\"", tools.Calls[1].Arguments);
        Assert.Equal(2, http.Requests.Count);  // the actions ran while the first answer streamed; one short round confirms they're done
        Assert.Equal("رسمت دايرة.", result.Reply);
        Assert.Equal(["رسمت دايرة."], spoken);
        Assert.True(result.FirstTokenMs >= 0 && result.FirstActionMs >= 0);
    }

    [Fact]
    public async Task The_providers_own_token_counts_are_kept_for_the_model_card()
    {
        var model = "usage-test-" + Guid.NewGuid().ToString("N")[..8];
        var http = new FakeModel([Text("Hi."), Finish("stop"), JsonSerializer.Serialize(new { choices = Array.Empty<object>(), usage = new { prompt_tokens = 1200, completion_tokens = 34 } })]);
        await Model(new FakeTools(), http, model).RunAsync("hello", [], null, default);
        Assert.True(http.Requests[0]["stream_options"]!["include_usage"]!.GetValue<bool>());
        var used = SpinoUsage.For(model);
        Assert.Equal((1, 1200, 34), (used.RequestsToday, used.InputToday, used.OutputToday));
        Assert.Equal((1, 1200, 34), (used.Requests, used.Input, used.Output));
        // Counts from another day are not today's.
        Assert.Equal(0, SpinoUsage.For(model, DateTimeOffset.Now.AddDays(2)).RequestsToday);
    }

    [Fact]
    public async Task Calls_sent_all_at_index_zero_with_their_own_ids_stay_separate()
    {
        // Gemini's OpenAI route sends every call with index 0, each with its own id and whole arguments.
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "open_app", """{"name":"paint"}""", "g1"), Call(0, "press_keys", """{"keys":"ctrl+n"}""", "g2"), Finish("tool_calls")],
            [Text("Done."), Finish("stop")]);
        await Model(tools, http).RunAsync("open paint and start a new picture", [], null, default);
        Assert.Equal(["open_app", "press_keys"], tools.Calls.Select(c => c.Tool));
        Assert.Contains("paint", tools.Calls[0].Arguments);
        Assert.Contains("ctrl+n", tools.Calls[1].Arguments);
    }

    [Fact]
    public async Task A_call_cut_off_by_the_length_limit_never_runs_and_the_model_goes_on()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "open_app", """{"name":"paint"}"""), Call(1, "draw_strokes", """{"strokes":[[[0,0],[10"""), Finish("length")],
            [Call(0, "draw_strokes", """{"strokes":[[[0,0],[10,10]]]}"""), Finish("tool_calls")],
            [Text("Drew it."), Finish("stop")]);
        var result = await Model(tools, http).RunAsync("draw a line in paint", [], null, default);
        Assert.Equal(["open_app", "draw_strokes"], tools.Calls.Select(c => c.Tool));
        Assert.Contains("[10,10]", tools.Calls[1].Arguments);
        var second = http.Requests[1]["messages"]!.AsArray();
        Assert.Contains("cut off", second[^1]!["content"]!.GetValue<string>());
        Assert.Equal(SpinoModel.MaxTokens, http.Requests[0]["max_tokens"]!.GetValue<int>());
        Assert.Equal("Drew it.", result.Reply);
    }

    [Fact]
    public async Task The_request_is_short_streamed_and_offers_only_safe_tools()
    {
        var http = new FakeModel([Text("تمام."), Finish("stop")]);
        await Model(new FakeTools(), http).RunAsync("hi", [new SpinoChatLine(true, "افتح كروم"), new SpinoChatLine(false, "فتحت كروم")], null, default);
        var body = http.Requests[0];
        Assert.Equal("/openai/v1/chat/completions", http.Paths[0]);
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.Equal("low", body["reasoning_effort"]!.GetValue<string>());
        var names = body["tools"]!.AsArray().Select(t => t!["function"]!["name"]!.GetValue<string>()).ToList();
        Assert.Contains("open_app", names);
        Assert.Contains("trex_handoff", names);
        Assert.DoesNotContain("contact_delete", names);
        Assert.DoesNotContain("force_close_app", names);
        Assert.Null(body["tools"]!.AsArray()[1]!["function"]!["parameters"]!["title"]);
        var roles = body["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()).ToList();
        Assert.Equal(["system", "user", "assistant", "user"], roles);
    }

    [Fact]
    public async Task Reasoning_effort_is_sent_only_to_models_that_take_it()
    {
        var http = new FakeModel([Text("ok"), Finish("stop")]);
        await Model(new FakeTools(), http, "llama-3.3-70b-versatile").RunAsync("hi", [], null, default);
        Assert.Null(http.Requests[0]["reasoning_effort"]);
    }

    [Fact]
    public async Task Looking_at_a_window_takes_a_second_round_with_what_was_found()
    {
        var tools = new FakeTools { Answer = (tool, _) => tool == "window_controls" ? new { ok = true, controls = new[] { new { id = 1, name = "Save" } } } : new { ok = true } };
        var http = new FakeModel(
            [Call(0, "window_controls", "{}"), Finish("tool_calls")],
            [Call(0, "click_control", """{"name":"Save"}"""), Text("هحفظ الملف دلوقتي. "), Finish("tool_calls")],
            [Text("حفظت الملف."), Finish("stop")]);
        var result = await Model(tools, http).RunAsync("احفظ الملف", [], null, default);
        Assert.Equal(3, http.Requests.Count);
        var second = http.Requests[1]["messages"]!.AsArray();
        Assert.Equal("tool", second[^1]!["role"]!.GetValue<string>());
        Assert.Contains("Save", second[^1]!["content"]!.GetValue<string>());
        Assert.Equal("assistant", second[^2]!["role"]!.GetValue<string>());
        Assert.Equal(["window_controls", "click_control"], tools.Calls.Select(c => c.Tool));
        Assert.Equal("حفظت الملف.", result.Reply);
    }

    [Fact]
    public async Task A_model_stuck_repeating_the_same_steps_is_stopped_and_the_error_is_said()
    {
        var tools = new FakeTools { Answer = (_, _) => new { ok = false, error = "no window" } };
        var http = new FakeModel([Call(0, "click_control", """{"name":"x"}"""), Finish("tool_calls")]);
        var result = await Model(tools, http).RunAsync("click x", [], null, default);
        // The very same step three rounds in a row is a loop, not work; then one request for the model's own words (none here, so
        // the tool's error shows). A job that makes progress has up to MaxRounds rounds.
        Assert.Equal(SpinoModel.SameStepsLimit + 1, http.Requests.Count);
        Assert.True(SpinoModel.MaxRounds >= 40);
        Assert.Equal("no window", result.Reply);
    }

    [Fact]
    public async Task A_model_that_only_says_it_understood_is_told_to_do_it_and_does()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Text("آه فهمتك، هدوّرلك على برنامج 3D مجاني. "), Finish("stop")],
            [Call(0, "open_url", """{"url":"https://threejs.org/editor"}"""), Finish("tool_calls")],
            [Text("فتحتلك محرر 3D مجاني من غير تسجيل."), Finish("stop")]);
        var spoken = new List<string>();
        var result = await Model(tools, http).RunAsync("افتحلي برنامج 3D مش محتاج تسجيل", [], spoken.Add, default);
        Assert.Equal(["open_url"], tools.Calls.Select(c => c.Tool));
        Assert.Equal(SpinoModel.DoItNow, http.Requests[1]["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>());
        Assert.Equal(["آه فهمتك، هدوّرلك على برنامج 3D مجاني.", "فتحتلك محرر 3D مجاني من غير تسجيل."], spoken);
        Assert.Contains("فتحتلك", result.Reply);
    }

    [Fact]
    public async Task A_model_that_gives_up_over_the_second_screen_is_told_it_can_and_finishes()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "screen_state", "{}"), Finish("tool_calls")],
            [Text("المحرر ظاهر على شاشة تانية خارج مساحة تفاعلي، فمش قادر أضيف الشخصية."), Finish("stop")],
            [Call(0, "click_control", """{"name":"Add"}"""), Finish("tool_calls")],
            [Text("ضفت الراجل العصاية."), Finish("stop")]);
        var spoken = new List<string>();
        var result = await Model(tools, http).RunAsync("ضيف راجل عصاية", [], spoken.Add, default);
        Assert.Equal(["screen_state", "click_control"], tools.Calls.Select(c => c.Tool));
        Assert.Equal(SpinoModel.KeepGoing, http.Requests[2]["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>());
        Assert.Equal("ضفت الراجل العصاية.", result.Reply);           // the giving up is never said
        Assert.DoesNotContain(spoken, line => line.Contains("مش قادر"));
    }

    [Fact]
    public async Task A_real_no_after_trying_again_is_said()
    {
        var http = new FakeModel([Text("I can't fly, I'm a program."), Finish("stop")], [Finish("stop")]);
        var spoken = new List<string>();
        var result = await Model(new FakeTools(), http).RunAsync("can you fly?", [], spoken.Add, default);
        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("I can't fly, I'm a program.", result.Reply);
        Assert.True(SpinoModel.GivesUp("مش قادر أستخدم الشاشة التانية"));
        Assert.False(SpinoModel.GivesUp("ضفتلك المكعب على الشاشة."));
    }

    [Fact]
    public async Task A_plain_answer_is_not_pushed_into_acting()
    {
        var http = new FakeModel([Text("الساعة خمسة ونص."), Finish("stop")]);
        var result = await Model(new FakeTools(), http).RunAsync("الساعة كام؟", [], null, default);
        Assert.Single(http.Requests);
        Assert.Equal("الساعة خمسة ونص.", result.Reply);
        Assert.True(SpinoModel.Promises("حاضر، هفتحلك كروم"));
        Assert.True(SpinoModel.Promises("I'll open it now"));
        Assert.False(SpinoModel.Promises("Chrome is open."));
        Assert.False(SpinoModel.Promises("هو ده الملف"));
    }

    [Fact]
    public async Task The_first_words_are_said_while_the_job_runs_and_new_tools_are_offered()
    {
        var tools = new FakeTools();
        var spoken = new List<string>();
        var http = new FakeModel([Text("حاضر، بفتحلك البينت. "), Call(0, "open_app", """{"name":"paint"}"""), Finish("tool_calls")],
            [Text("فتحت البينت."), Finish("stop")]);
        await Model(tools, http).RunAsync("افتح البينت", [], line => { lock (spoken) spoken.Add(line + "@" + tools.Calls.Count); }, default);
        // The acknowledgement was said before the app was opened, not held back until the end.
        Assert.Equal("حاضر، بفتحلك البينت.@0", spoken[0]);
        Assert.Contains("routine_save", SpinoModel.Offered);
        Assert.Contains("app_guide", SpinoModel.Offered);
        Assert.DoesNotContain("routine_delete", SpinoModel.Offered);
    }

    [Fact]
    public async Task Tools_split_across_chunks_are_put_back_together()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "open_app", """{"na""", "c0"), Call(0, "", """me":"chrome"}"""), Finish("tool_calls")], [Finish("stop")],
            [Text("Chrome is open."), Finish("stop")]);
        var result = await Model(tools, http).RunAsync("open chrome", [], null, default);
        Assert.Equal("""{"name":"chrome"}""", tools.Calls.Single().Arguments);
        // Done and silent: the model is asked once more, without tools, for its own words. Nothing is a fixed line.
        Assert.Equal("Chrome is open.", result.Reply);
        Assert.Null(http.Requests[^1]["tools"]);
    }

    [Fact]
    public async Task Unknown_tools_are_refused_without_calling_anything()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "contact_delete", "{}"), Finish("tool_calls")], [Text("مقدرش."), Finish("stop")]);
        var result = await Model(tools, http).RunAsync("امسح ماما", [], null, default);
        Assert.Empty(tools.Calls);
        Assert.Equal("مقدرش.", result.Reply);
    }

    [Fact]
    public async Task A_handoff_goes_to_trex_without_touching_the_computer()
    {
        var tools = new FakeTools();
        var http = new FakeModel([Call(0, "trex_handoff", """{"request":"اعمل موقع لمطعم"}"""), Finish("tool_calls")]);
        var result = await Model(tools, http).RunAsync("اعمل لي موقع لمطعم", [], null, default);
        Assert.Equal("اعمل موقع لمطعم", result.Handoff);
        Assert.Empty(tools.Calls);
    }

    [Fact]
    public async Task A_service_that_is_full_for_a_moment_is_waited_for()
    {
        var http = new FakeModel([Text("تمام."), Finish("stop")]) { Busy = new(["Limit 8000, Used 4071. Please try again in 40ms.", "Please try again in 0.05s."]) };
        var result = await Model(new FakeTools(), http).RunAsync("hi", [], null, default);
        Assert.Equal("تمام.", result.Reply);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task A_service_that_is_full_for_the_day_is_reported_at_once()
    {
        var http = new FakeModel([Text("x")]) { Busy = new(["Limit reached. Please try again in 7m12.5s."]) };
        var result = await Model(new FakeTools(), http).RunAsync("hi", [], null, default);
        Assert.True(result.Failed);
        Assert.Contains("7m12.5s", result.Error);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task A_refused_key_is_reported_plainly()
    {
        var http = new FakeModel([Text("x")]) { Status = HttpStatusCode.Unauthorized };
        var result = await Model(new FakeTools(), http).RunAsync("hi", [], null, default);
        Assert.True(result.Failed);
        Assert.Contains("401", result.Error);
        Assert.Contains("bad key", result.Error);
    }

    [Fact]
    public async Task The_engine_sends_every_request_to_the_model_and_keeps_drafts_pending()
    {
        var tools = new FakeTools
        {
            Answer = (tool, _) => tool == "whatsapp_draft" ? new { ok = true, needs_confirmation = new { to = "ماما", text = "أنا جاي" } } : (object)new { ok = true },
        };
        var http = new FakeModel([Call(0, "whatsapp_draft", """{"contact":"ماما","text":"أنا جاي"}"""), Finish("tool_calls")],
            [Text("جهزت الرسالة لماما. "), Finish("stop")]);
        var engine = new SpinoEngine(tools) { Model = Model(tools, http) };
        var spoken = new List<string>();
        var turn = await engine.HandleAsync("قول لماما إني جاي", default, [], spoken.Add);
        Assert.True(turn.AskedModel && turn.Spoken);
        Assert.Equal(new SpinoPendingMessage("ماما", "أنا جاي"), engine.Pending);
        Assert.DoesNotContain(tools.Calls, c => c.Tool == "spino_confirm_send");
        Assert.Equal("openai/gpt-oss-20b", turn.Timings.Path);
        Assert.Equal(["جهزت الرسالة لماما."], spoken);
        Assert.Contains(turn.Actions, a => a.StartsWith("whatsapp_draft", StringComparison.Ordinal));
    }

    [Fact]
    public void Sentences_are_cut_for_the_voice_as_they_stream()
    {
        var said = new List<string>();
        var splitter = new SentenceSplitter(said.Add);
        foreach (var piece in new[] { "فتحت كروم ", "يا باشا. ودلوقتي ", "بفتح اليوتيوب! ", "ok", " done" }) splitter.Add(piece);
        Assert.Equal(["فتحت كروم يا باشا.", "ودلوقتي بفتح اليوتيوب!"], said);
        splitter.Flush();
        Assert.Equal("ok done", said[^1]);
    }

    [Fact]
    public void Providers_cover_the_big_services_and_need_their_keys()
    {
        var ids = SpinoProviders.Presets.Select(p => p.Id).ToList();
        Assert.Contains("groq", ids);
        Assert.Contains("openai", ids);
        Assert.Contains("gemini", ids);
        Assert.Contains("anthropic", ids);
        Assert.Contains("ollama-local", ids);
        Assert.All(SpinoProviders.Presets, p => Assert.True(p.BaseUrl.StartsWith("https://", StringComparison.Ordinal) || p.BaseUrl.StartsWith("http://127.0.0.1", StringComparison.Ordinal)));
        var groq = SpinoProviders.Presets.Single(p => p.Id == "groq");
        Assert.Equal("whisper-large-v3-turbo", groq.SpeechModel);
        Assert.Equal("openai/gpt-oss-120b", groq.ChatModel);
        var extra = SpinoProviders.All([new Trex.Core.Agents.ProviderProfile { Id = "mine", Name = "Mine", BaseUrl = "https://x.example/v1/" }]);
        Assert.Equal("https://x.example/v1", extra.Single(p => p.Id == "mine").BaseUrl);
    }
}

public sealed class SpinoHearingTests
{
    private static short[] Frame(short value = 0) => Enumerable.Repeat(value, SileroVad.FrameSamples).ToArray();

    private const short Quiet = 20, Voice = 4000;

    [Fact]
    public void An_utterance_starts_after_a_little_speech_and_ends_after_a_pause()
    {
        var segmenter = new SpeechSegmenter { EndOfSpeechMs = 320, StartFrames = 3, LeadInFrames = 2 };
        var events = new List<SpeechEvent>();
        for (var i = 0; i < 5; i++) events.Add(segmenter.Feed(Frame(Quiet), 0.1f));
        for (var i = 0; i < 20; i++) events.Add(segmenter.Feed(Frame(Voice), 0.9f));
        for (var i = 0; i < 12; i++) events.Add(segmenter.Feed(Frame(Quiet), 0.05f));
        Assert.Equal(1, events.Count(e => e == SpeechEvent.Started));
        Assert.Equal(1, events.Count(e => e == SpeechEvent.Ended));
        Assert.Equal(7, events.IndexOf(SpeechEvent.Started));  // third speech frame
        // lead-in (2 frames) + the 3 frames that started it + the rest of the speech + the pause that ended it
        Assert.Equal((2 + 3 + 17 + 10) * SileroVad.FrameSamples, segmenter.Utterance.Length);
        Assert.Equal(Quiet, segmenter.Utterance[0]);
    }

    [Fact]
    public void A_cough_is_too_short_to_count()
    {
        var segmenter = new SpeechSegmenter { EndOfSpeechMs = 160, StartFrames = 2, MinSpeechMs = 250, LeadInFrames = 0 };
        var events = new List<SpeechEvent>();
        for (var i = 0; i < 3; i++) events.Add(segmenter.Feed(Frame(Voice), 0.9f));
        for (var i = 0; i < 6; i++) events.Add(segmenter.Feed(Frame(Quiet), 0.0f));
        Assert.Contains(SpeechEvent.TooShort, events);
        Assert.DoesNotContain(SpeechEvent.Ended, events);
    }

    [Fact]
    public void While_spino_talks_only_clear_speech_interrupts_it()
    {
        var segmenter = new SpeechSegmenter { Strict = true };
        for (var i = 0; i < 20; i++) Assert.Equal(SpeechEvent.None, segmenter.Feed(Frame(Voice), 0.7f));  // its own voice from the speakers
        var started = Enumerable.Range(0, 12).Select(_ => segmenter.Feed(Frame(Voice), 0.95f)).ToList();
        Assert.Contains(SpeechEvent.Started, started);
    }

    [Fact]
    public void Very_long_speech_is_cut_so_it_is_still_heard()
    {
        var segmenter = new SpeechSegmenter { MaxSpeechMs = 1000, StartFrames = 1 };
        var events = Enumerable.Range(0, 60).Select(_ => segmenter.Feed(Frame(Voice), 0.9f)).ToList();
        Assert.Contains(SpeechEvent.Ended, events);
    }

    [Fact]
    public void Silence_never_starts_anything_even_when_the_detector_is_fooled()
    {
        var segmenter = new SpeechSegmenter();
        // Near-silent frames that the voice detector wrongly scores as speech: too quiet to be a voice.
        var events = Enumerable.Range(0, 300).Select(_ => segmenter.Feed(Frame(30), 0.9f)).ToList();
        Assert.DoesNotContain(SpeechEvent.Started, events);
    }

    [Fact]
    public void A_fan_is_learned_and_only_a_voice_above_it_counts()
    {
        var segmenter = new SpeechSegmenter();
        var noise = new Random(7);
        short[] Fan(int loudness) => Enumerable.Range(0, SileroVad.FrameSamples).Select(_ => (short)noise.Next(-loudness, loudness)).ToArray();
        // Five seconds of a loud fan, mostly scored as not speech, sometimes fooling the detector.
        var events = new List<SpeechEvent>();
        for (var i = 0; i < 160; i++) events.Add(segmenter.Feed(Fan(2500), i % 7 == 0 ? 0.8f : 0.15f));
        // The fan alone, with the detector fooled for a long stretch: still not loud enough over the room to count.
        for (var i = 0; i < 40; i++) events.Add(segmenter.Feed(Fan(2500), 0.85f));
        Assert.DoesNotContain(SpeechEvent.Started, events);
        Assert.InRange(segmenter.NoiseFloor, 0.02, 0.06);
        // A real voice, clearly louder than the fan, is heard.
        var voice = Enumerable.Range(0, 40).Select(_ => segmenter.Feed(Fan(14000), 0.95f)).ToList();
        Assert.Contains(SpeechEvent.Started, voice);
    }

    /// <summary>ONNX Runtime ships no native library for Intel Macs, so Silero can't load there (Spino listens through the browser instead).</summary>
    public sealed class VadFactAttribute : FactAttribute
    {
        public VadFactAttribute()
        {
            if (OperatingSystem.IsMacOS() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64)
                Skip = "ONNX Runtime has no Intel Mac build.";
        }
    }

    [VadFact]
    public void The_voice_detector_model_loads_and_hears_silence_as_silence()
    {
        using var vad = new SileroVad();
        var silence = new float[SileroVad.FrameSamples];
        var probabilities = Enumerable.Range(0, 20).Select(_ => vad.Probability(silence)).ToList();
        Assert.All(probabilities, p => Assert.InRange(p, 0f, 0.2f));
        var noise = new Random(1);
        var hiss = Enumerable.Range(0, SileroVad.FrameSamples).Select(_ => (float)(noise.NextDouble() - 0.5) * 0.02f).ToArray();
        Assert.InRange(vad.Probability(hiss), 0f, 0.5f);
        Assert.Throws<ArgumentException>(() => vad.Probability(new float[10]));
    }

    [VadFact]
    public void One_frame_takes_well_under_a_millisecond_or_two()
    {
        using var vad = new SileroVad();
        var frame = new float[SileroVad.FrameSamples];
        for (var i = 0; i < 20; i++) vad.Probability(frame);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 200; i++) vad.Probability(frame);
        Assert.True(clock.Elapsed.TotalMilliseconds / 200 < 5, $"{clock.Elapsed.TotalMilliseconds / 200:F2} ms a frame");
    }

    private sealed class FakeSpeech : HttpMessageHandler
    {
        public string Body = "";
        public string Answer = """{"text":" افتح Chrome وروح على YouTube ","language":"arabic"}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = Encoding.Latin1.GetString(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            Assert.Equal("/openai/v1/audio/transcriptions", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Speech_goes_to_whisper_as_wav_and_mixed_words_come_back_as_said()
    {
        var http = new FakeSpeech();
        var whisper = new SpinoWhisper(new SpinoEndpoint("groq", "Groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", "k"), http);
        var heard = await whisper.TranscribeAsync(new short[16000], "auto", default);
        Assert.Equal("افتح Chrome وروح على YouTube", heard.Text);
        Assert.Equal("ar", heard.Language);
        Assert.Contains("RIFF", http.Body);
        Assert.Contains("whisper-large-v3-turbo", http.Body);
        Assert.DoesNotContain("name=language", http.Body);  // auto: Whisper picks, so mixed speech isn't forced into one language
        await whisper.TranscribeAsync(new short[16000], "en", default);
        Assert.Contains("name=language", http.Body);
    }

    [Theory]
    [InlineData("ar-en", "ar")]
    [InlineData("ar", "ar")]
    [InlineData("en", "en")]
    [InlineData("fr", "fr")]
    [InlineData("de", "de")]
    [InlineData("old-value", "ar")]
    public async Task Whisper_is_told_the_chosen_language_so_arabic_is_never_written_as_another_language(string setting, string told)
    {
        var http = new FakeSpeech();
        var whisper = new SpinoWhisper(new SpinoEndpoint("groq", "Groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", "k"), http);
        await whisper.TranscribeAsync(new short[16000], setting, default);
        Assert.Matches("name=language\\r\\n\\r\\n" + told + "\\r\\n", http.Body);
    }

    [Fact]
    public void Every_language_has_a_name_a_voice_and_a_reply_rule()
    {
        Assert.Equal("ar-en", SpinoLanguages.All[0].Code);
        Assert.Equal("ar-en", new Trex.Core.Settings.TrexSettings().SpinoTalkLanguage);
        foreach (var (code, name) in SpinoLanguages.All)
        {
            Assert.NotEqual("", name);
            Assert.Matches("^[a-z]{2}-[A-Z]{2}$", SpinoLanguages.Culture(code));
            Assert.StartsWith("Reply", SpinoLanguages.ReplyRule(code).Replace("The person speaks Egyptian Arabic mixed with English words; reply", "Reply"));
        }
        Assert.Null(SpinoLanguages.Whisper("auto"));
        Assert.Contains("French", SpinoModel.Instructions(DateTime.Now, "fr"));
    }

    [Theory]
    [InlineData("ترجمة نانسي قنقر", true)]
    [InlineData("Thank you for watching!", true)]
    [InlineData("اشتركوا في القناة", true)]
    [InlineData("", true)]
    [InlineData("you", true)]
    [InlineData("no no no no", true)]
    [InlineData("ssssssss", true)]
    [InlineData("...", true)]
    [InlineData("افتح كروم", false)]
    [InlineData("open notepad", false)]
    public void What_whisper_makes_up_from_silence_is_dropped(string text, bool noise) => Assert.Equal(noise, SpinoWhisper.IsNoise(text));

    [Fact]
    public async Task No_prompt_is_sent_so_whisper_has_no_sample_sentences_to_invent()
    {
        var http = new FakeSpeech();
        var whisper = new SpinoWhisper(new SpinoEndpoint("groq", "Groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", "k"), http);
        await whisper.TranscribeAsync(new short[16000], "auto", default);
        Assert.DoesNotContain("name=prompt", http.Body);
    }

    [Fact]
    public async Task Segments_whisper_was_unsure_of_are_dropped()
    {
        var http = new FakeSpeech
        {
            Answer = """
            {"text":" افتح كروم شكرا للمشاهدة","language":"arabic","segments":[
              {"text":" افتح كروم","avg_logprob":-0.2,"no_speech_prob":0.05,"compression_ratio":1.1},
              {"text":" شكرا للمشاهدة","avg_logprob":-1.3,"no_speech_prob":0.9,"compression_ratio":1.0}]}
            """,
        };
        var whisper = new SpinoWhisper(new SpinoEndpoint("groq", "Groq", "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", "k"), http);
        Assert.Equal("افتح كروم", (await whisper.TranscribeAsync(new short[16000], "auto", default)).Text);
        http.Answer = """{"text":" افتح كروم","segments":[{"text":" افتح كروم","avg_logprob":-1.2,"no_speech_prob":0.7,"compression_ratio":1.0}]}""";
        var unsure = await whisper.TranscribeAsync(new short[16000], "auto", default);
        Assert.Equal("", unsure.Text);
        Assert.NotEqual("", unsure.Rejected);
    }

    [Fact]
    public void A_wav_header_is_written_for_16k_mono()
    {
        var wav = SpinoWhisper.Wav(new short[] { 1, -1, 300 });
        Assert.Equal(44 + 6, wav.Length);
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));
        Assert.Equal(300, BitConverter.ToInt16(wav, 48));
    }

    [Fact]
    public void The_conversation_is_kept_and_reloaded()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spino-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var history = new SpinoHistory(folder);
            history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "افتح كروم"));
            history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "فتحت كروم", new SpinoTimings(310, -1, 40, 360, "instant"), ["open_app"]));
            var loaded = new SpinoHistory(folder).Load();
            Assert.Equal(2, loaded.Count);
            Assert.Equal("فتحت كروم", loaded[1].Text);
            Assert.Equal(360, loaded[1].Timings!.TotalMs);
            Assert.Equal("heard 310ms · acted 40ms · total 360ms · instant, no model", loaded[1].Timings!.Line());
            history.Clear();
            Assert.Empty(history.Load());
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void The_talk_sent_with_a_request_reaches_far_back_and_stays_within_its_budget()
    {
        var history = new List<SpinoChatLine>();
        for (var i = 0; i < 60; i++) history.Add(new SpinoChatLine(i % 2 == 0, (i % 2 == 0 ? "request " : "answer ") + i + " " + new string('x', 900)));
        var recent = SpinoModel.Recent(history);
        Assert.True(recent.Count >= 16);                                    // well past the request before last
        Assert.True(recent[0].FromPerson);                                  // a chat starts with the person
        Assert.StartsWith("answer 59", recent[^1].Text);
        Assert.True(recent.Sum(line => line.Text.Length) <= 16000 + 2000);
        Assert.True(recent[0].Text.Length <= 401);                          // older lines shortened, newest whole
        Assert.Equal(history[^1].Text, recent[^1].Text);
    }

    [Fact]
    public void A_tool_result_is_made_small_before_the_model_reads_it()
    {
        var controls = Enumerable.Range(1, 100).Select(i => new { id = i, name = "زر " + i, note = (string?)null }).ToArray();
        var result = JsonSerializer.SerializeToElement(new { ok = true, front = "الرسام", empty = "", none = Array.Empty<int>(), controls });
        var small = SpinoModel.Compact(result);
        Assert.Contains("الرسام", small);                       // Arabic stays letters, not \u escapes
        Assert.DoesNotContain("empty", small);
        Assert.DoesNotContain("none", small);
        Assert.DoesNotContain("note", small);
        Assert.Contains("+60 more", small);
        Assert.True(small.Length < result.GetRawText().Length / 3);
    }
}
