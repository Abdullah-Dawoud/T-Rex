using System.Net;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Spino;
using Xunit;

namespace Trex.Tests;

public sealed class SpinoSpeakersTests
{
    private sealed class FakeServices(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request, body));
            return answer(request);
        }
    }

    private static IPlatformService Platform() => PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "spino-speakers-" + Guid.NewGuid().ToString("N")));

    private static HttpResponseMessage Audio(byte value) => new(HttpStatusCode.OK) { Content = new ByteArrayContent([value, value, value]) };

    [Fact]
    public async Task Each_service_gets_the_request_its_API_documents()
    {
        var platform = Platform();
        var fake = new FakeServices(request => request.RequestUri!.Host == "texttospeech.googleapis.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"audioContent\":\"" + Convert.ToBase64String([7, 7]) + "\"}") }
            : Audio(1));
        var speakers = new SpinoSpeakers(platform, fake);
        SpinoSpeaker Add(string kind, string voice = "", string where = "")
        {
            var speaker = new SpinoSpeaker { Kind = kind, Voice = voice, Where = where };
            Assert.True(speakers.SaveKey(speaker, "key-" + kind));
            return speaker;
        }

        await speakers.SpeakWithAsync(Add("elevenlabs", "abc"), "أهلاً", true, CancellationToken.None);
        var (request, body) = fake.Seen[^1];
        Assert.Equal("https://api.elevenlabs.io/v1/text-to-speech/abc?output_format=mp3_44100_128", request.RequestUri!.ToString());
        Assert.Equal("key-elevenlabs", request.Headers.GetValues("xi-api-key").Single());
        Assert.Equal("eleven_flash_v2_5", JsonDocument.Parse(body).RootElement.GetProperty("model_id").GetString());

        await speakers.SpeakWithAsync(Add("openai"), "hi", false, CancellationToken.None);
        (request, body) = fake.Seen[^1];
        Assert.Equal("https://api.openai.com/v1/audio/speech", request.RequestUri!.ToString());
        Assert.Equal("Bearer key-openai", request.Headers.Authorization!.ToString());
        Assert.Equal("alloy", JsonDocument.Parse(body).RootElement.GetProperty("voice").GetString());

        await speakers.SpeakWithAsync(Add("azure", "ar-EG-ShakirNeural", "westeurope"), "أهلاً & مرحب", true, CancellationToken.None);
        (request, body) = fake.Seen[^1];
        Assert.Equal("https://westeurope.tts.speech.microsoft.com/cognitiveservices/v1", request.RequestUri!.ToString());
        Assert.Equal("key-azure", request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single());
        Assert.Contains("<voice name='ar-EG-ShakirNeural'>أهلاً &amp; مرحب</voice>", body);
        Assert.Contains("xml:lang='ar-EG'", body);

        var google = await speakers.SpeakWithAsync(Add("google"), "hi", false, CancellationToken.None);
        Assert.Equal([7, 7], google.Audio);
        Assert.Equal("key-google", fake.Seen[^1].Request.Headers.GetValues("X-Goog-Api-Key").Single());

        await speakers.SpeakWithAsync(Add("deepgram"), "hi", false, CancellationToken.None);
        Assert.Equal("Token key-deepgram", fake.Seen[^1].Request.Headers.Authorization!.ToString());
        Assert.StartsWith("https://api.deepgram.com/v1/speak?model=aura-2-thalia-en", fake.Seen[^1].Request.RequestUri!.ToString());

        await speakers.SpeakWithAsync(Add("cartesia", "v1"), "hi", false, CancellationToken.None);
        Assert.Equal("key-cartesia", fake.Seen[^1].Request.Headers.GetValues("X-API-Key").Single());
        Assert.Equal("v1", JsonDocument.Parse(fake.Seen[^1].Body).RootElement.GetProperty("voice").GetProperty("id").GetString());

        await speakers.SpeakWithAsync(Add("openai-compatible", "nova", "https://tts.example.test/v1/"), "hi", false, CancellationToken.None);
        Assert.Equal("https://tts.example.test/v1/audio/speech", fake.Seen[^1].Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task When_a_key_runs_out_the_next_voice_speaks_and_without_failover_none_does()
    {
        var platform = Platform();
        var fake = new FakeServices(request => request.Headers.TryGetValues("xi-api-key", out var keys) && keys.Single() == "empty"
            ? new HttpResponseMessage(HttpStatusCode.PaymentRequired) { Content = new StringContent("{\"detail\":\"quota_exceeded\"}") }
            : Audio(2));
        var speakers = new SpinoSpeakers(platform, fake);
        var spent = new SpinoSpeaker { Kind = "elevenlabs", Label = "spent" };
        var off = new SpinoSpeaker { Kind = "elevenlabs", Label = "off", Enabled = false };
        var second = new SpinoSpeaker { Kind = "openai", Label = "second" };
        speakers.SaveKey(spent, "empty");
        speakers.SaveKey(off, "fine");
        speakers.SaveKey(second, "fine");
        var list = new List<SpinoSpeaker> { spent, off, second };
        var failures = new List<string>();

        var speech = await speakers.SpeakAsync(list, spent.Id, failover: true, "hi", false, (speaker, problem) => failures.Add(speaker.Label + ": " + problem), CancellationToken.None);
        Assert.NotNull(speech);
        Assert.Equal(second.Id, speech!.SpeakerId);
        Assert.Single(failures);
        Assert.Contains("402", failures[0]);
        Assert.DoesNotContain(fake.Seen, seen => seen.Request.Headers.TryGetValues("xi-api-key", out var keys) && keys.Single() == "fine");

        Assert.Null(await speakers.SpeakAsync(list, spent.Id, failover: false, "hi", false, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_voice_with_no_key_is_skipped_and_its_key_never_reaches_the_settings()
    {
        var platform = Platform();
        var speakers = new SpinoSpeakers(platform, new FakeServices(_ => Audio(3)));
        var nokey = new SpinoSpeaker { Kind = "openai" };
        var keyed = new SpinoSpeaker { Kind = "openai" };
        speakers.SaveKey(keyed, "sk-secret");
        var speech = await speakers.SpeakAsync([nokey, keyed], nokey.Id, true, "hi", false, null, CancellationToken.None);
        Assert.Equal(keyed.Id, speech!.SpeakerId);
        var json = JsonSerializer.Serialize(new Trex.Core.Settings.TrexSettings { SpinoSpeakers = [nokey, keyed] });
        Assert.DoesNotContain("sk-secret", json);
        speakers.Forget(keyed);
        Assert.Null(speakers.Key(keyed));
    }
}

public sealed class SpinoChatsTests
{
    [Fact]
    public void Chats_are_listed_newest_first_with_the_first_request_as_title_and_the_old_history_kept()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spino-chats-" + Guid.NewGuid().ToString("N"));
        new SpinoHistory(folder).Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "old request"));
        var chats = new SpinoChats(folder);
        var old = Assert.Single(chats.List());
        Assert.Equal("old request", old.Title);
        Assert.False(File.Exists(Path.Combine(folder, "history.jsonl")));

        var id = SpinoChats.NewId();
        Assert.Empty(chats.Open(id).Load());
        Assert.Single(chats.List());
        var history = chats.Open(id);
        history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "hello"));
        history.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, new string('ا', 60)));
        File.SetLastWriteTimeUtc(history.FilePath, DateTime.UtcNow.AddMinutes(1));
        var listed = chats.List();
        Assert.Equal(id, listed[0].Id);
        Assert.EndsWith("…", listed[0].Title);
        Assert.Equal(2, listed.Count);

        chats.Delete(id);
        Assert.Equal(old.Id, Assert.Single(chats.List()).Id);
        Assert.False(SpinoChats.IsValidId("../x"));
        Assert.Throws<ArgumentException>(() => chats.Open("../x"));
    }
}

public sealed class SpinoHearingGuardTests
{
    [Fact]
    public void Spinos_own_voice_heard_back_through_the_speakers_never_counts_as_the_person()
    {
        var now = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var guard = new SpinoHearingGuard { Now = () => now };
        guard.Spoke("عدلت الصفحة وضفت أربع زراير كل واحد بلون مختلف");
        // Speech to text rarely writes the echo back word for word.
        Assert.False(guard.IsTalkingOver("عدلت الصفحه وضفت اربعه زراير كل واحد بلون", final: true));
        Assert.Equal("Spino's own voice", guard.Check("عدّلت الصفحة وضفت أربع زرار كل واحد بلون مختلف"));
        // The person's own words still get through, even when they share a word with what Spino said.
        Assert.True(guard.IsTalkingOver("استنى خليه أحمر بس", final: true));
        Assert.Equal("", guard.Check("افتح الصفحة في كروم"));
    }

    [Fact]
    public void Spinos_own_voice_coming_back_through_the_microphone_is_ignored()
    {
        var now = DateTime.UtcNow;
        var guard = new SpinoHearingGuard { Now = () => now };
        guard.Spoke("تمام، فتحت كروم.");
        Assert.Equal("Spino's own voice", guard.Check("تمام فتحت كروم"));
        now = now.AddSeconds(30);
        Assert.Equal("", guard.Check("تمام فتحت كروم"));
    }

    [Fact]
    public void The_same_sentence_heard_twice_in_a_few_seconds_runs_once()
    {
        var now = DateTime.UtcNow;
        var guard = new SpinoHearingGuard { Now = () => now };
        Assert.Equal("", guard.Check("open notepad"));
        now = now.AddSeconds(2);
        Assert.Equal("heard twice", guard.Check("Open Notepad."));
        now = now.AddSeconds(12);
        Assert.Equal("", guard.Check("open notepad"));
    }

    [Theory]
    [InlineData("افتح كروم وروح على يوتيوب وبعدين اكتب حاجة وبعدين افتح البينت وارسم دايرة كبيرة جدا", 0.6, true)]
    [InlineData("افتح كروم", 0.8, false)]
    [InlineData("سبحان الله", 1.0, true)]
    [InlineData("ابعت لماما إني جاي", 1.5, false)]
    public void Too_many_words_for_the_sound_and_fillers_are_noise(string text, double seconds, bool noise) =>
        Assert.Equal(noise, SpinoHearingGuard.LooksLikeNoise(text, seconds).Length > 0);

    [Fact]
    public void Arabic_spelling_variants_count_as_the_same_words()
    {
        Assert.Equal(SpinoHearingGuard.Normalize("أفتح الإيميل"), SpinoHearingGuard.Normalize("افتح الايميل"));
        Assert.Equal(1.0, SpinoHearingGuard.Overlap("افتح كروم", "افتح كروم دلوقتي"));
    }
}

public sealed class SpinoBrainTests
{
    private sealed class Tools : ISpinoTools
    {
        public List<string> Calls { get; } = [];
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            Calls.Add(tool);
            object answer = tool == "window_controls" ? new { ok = true, controls = new[] { new { id = 3, name = "Save" } } } : new { ok = true };
            return Task.FromResult(JsonSerializer.SerializeToElement(answer));
        }
        public Task<IReadOnlyList<Trex.Core.Connections.McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Trex.Core.Connections.McpToolDescription>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Trex.Core.TrexCore Core() => new(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "spino-brain-" + Guid.NewGuid().ToString("N"))));

    private static SpinoOpenCode NoServer() => SpinoOpenCode.Attached(new Uri("http://127.0.0.1:9/"), "x");

    [Fact]
    public async Task The_model_gets_only_Spinos_prompt_and_Spino_runs_the_tools_itself()
    {
        var tools = new Tools();
        var asked = new List<(string System, string Message)>();
        var thinker = new SpinoOpenCodeThinker(tools, NoServer(), "opencode/deepseek-v4.1-flash-free")
        {
            Ask = (system, message, _) =>
            {
                asked.Add((system, message));
                return Task.FromResult<string?>(asked.Count == 1
                    ? "```json\n{\"say\": \"حاضر\", \"calls\": [{\"tool\": \"open_app\", \"args\": {\"name\": \"notepad\"}}, {\"tool\": \"window_controls\", \"args\": {}}], \"done\": false, \"handoff\": \"\"}\n```"
                    : asked.Count == 2
                        ? "{\"say\": \"حفظته\", \"calls\": [{\"tool\": \"click_control\", \"args\": {\"name\": \"Save\"}}, {\"tool\": \"force_close_app\", \"args\": {}}]}"
                        : "{\"say\": \"حفظت الملف\", \"calls\": []}");
            },
        };
        var spoken = new List<string>();
        var result = await thinker.RunAsync("افتح المفكرة واحفظ", [], spoken.Add, default);
        // force_close_app is never offered, so never run; after acting, Spino looks at the screen before the model's next step.
        // A step that failed (force_close_app isn't offered) gets one more round, after a fresh look at the screen.
        Assert.Equal(["open_app", "window_controls", "screen_state", "click_control", "screen_state"], tools.Calls);
        Assert.Contains(result.Tools, run => run.Name == "force_close_app" && run.Result.GetProperty("ok").GetBoolean() == false);
        Assert.Equal("حفظت الملف", result.Reply);         // only the last words: the steps are never narrated
        Assert.Equal(["حفظت الملف"], spoken);
        Assert.Equal("OpenCode · deepseek-v4.1-flash-free", thinker.Label);
        Assert.Contains("You are Spino", asked[0].System);
        Assert.Contains("Answer with only this JSON", asked[0].System);
        Assert.Contains("Egyptian Arabic", asked[0].System);
        // One mode only: nothing about planning, and no sample requests in the prompt.
        Assert.DoesNotContain("plan", asked[0].System, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ماما", asked[0].System);
        Assert.Contains("افتح المفكرة واحفظ", asked[0].Message);
        Assert.Contains("Save", asked[1].Message);   // the second round sees what the first round's tools answered
        Assert.Contains("screen now", asked[1].Message);
        Assert.Equal(3, asked.Count);                // the failed step's extra round, then nothing more to do
        // The prompt is general: no app, site or task names anywhere in it.
        foreach (var name in new[] { "paint", "chrome", "notepad", "youtube", "excel", "pyramid", "blender", "الرسام", "كروم" })
            Assert.DoesNotContain(name, asked[0].System, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_model_that_fails_is_said_plainly_and_the_backup_answers()
    {
        var tools = new Tools();
        var primary = new SpinoOpenCodeThinker(tools, NoServer(), "opencode/x") { Ask = (_, _, _) => throw new InvalidOperationException("The model failed: busy") };
        var failed = await primary.RunAsync("hi", [], null, default);
        Assert.True(failed.Failed);
        Assert.Contains("busy", failed.Error);
        var backup = new SpinoOpenCodeThinker(tools, NoServer(), "opencode/y") { Ask = (_, _, _) => Task.FromResult<string?>("{\"say\": \"done\"}") };
        var result = await new SpinoBackedThinker(primary, backup).RunAsync("hi", [], null, default);
        Assert.Equal("done", result.Reply);
        Assert.False(result.Failed);
    }

    [Fact]
    public async Task A_picked_model_stays_picked_agents_can_be_picked_and_nothing_thinks_without_one()
    {
        var core = Core();
        Assert.Equal("", core.Settings.SpinoBrain);
        Assert.Equal("", SpinoBrains.Resolve(core, "trex"));            // no OpenCode, no key on this machine
        // Any T-Rex agent can be picked, like in T-Rex; OpenCode always takes Spino's own faster route.
        Assert.Equal("agent:claude|claude-haiku-4-5", SpinoBrains.Resolve(core, "agent:claude|claude-haiku-4-5"));
        Assert.Equal("opencode:opencode/x", SpinoBrains.Resolve(core, "agent:opencode|opencode/x"));
        Assert.Equal("claude-haiku-4-5", SpinoBrains.Describe("agent:claude|claude-haiku-4-5"));
        var notReady = Assert.IsType<SpinoUnavailable>(SpinoBrains.Create(core, new Tools(), "agent:claude|claude-haiku-4-5", null, null));
        Assert.Contains("isn't ready", (await notReady.RunAsync("hi", [], null, default)).Error);
        // The picked model is never swapped for another: when it can't answer, every request says why.
        var noKey = Assert.IsType<SpinoUnavailable>(SpinoBrains.Create(core, new Tools(), "api:groq|openai/gpt-oss-20b", null, null));
        Assert.Contains("no key", (await noKey.RunAsync("hi", [], null, default)).Error);
        var noOpenCode = Assert.IsType<SpinoUnavailable>(SpinoBrains.Create(core, new Tools(), "opencode:opencode/deepseek-v4.1-flash-free", null, null));
        Assert.Equal("deepseek-v4.1-flash-free", noOpenCode.Label);
        Assert.Contains("OpenCode isn't found", (await noOpenCode.RunAsync("hi", [], null, default)).Error);
        Assert.Equal("opencode:opencode/deepseek-v4.1-flash-free", SpinoBrains.Resolve(core, "opencode:opencode/deepseek-v4.1-flash-free"));
        Assert.IsType<SpinoOpenCodeThinker>(SpinoBrains.Create(core, new Tools(), "opencode:opencode/deepseek-v4.1-flash-free", null, NoServer()));

        SpinoProviders.SaveKey(core.Platform, "groq", "gsk_test");
        Assert.Equal("api:groq|openai/gpt-oss-120b", SpinoBrains.Resolve(core, "trex"));
        Assert.IsType<SpinoModel>(SpinoBrains.Create(core, new Tools(), "api:groq|llama-3.3-70b-versatile", null, null));
        Assert.Equal("llama-3.3-70b-versatile", SpinoBrains.Describe("api:groq|llama-3.3-70b-versatile"));
        Assert.Equal("deepseek-v4.1-flash-free", SpinoBrains.Describe("opencode:opencode/deepseek-v4.1-flash-free"));
    }

    [Fact]
    public void Model_lists_keep_chat_models_only()
    {
        using var listed = JsonDocument.Parse("""{"data":[{"id":"llama-3.3-70b"},{"id":"whisper-large-v3"},{"id":"openai/gpt-oss-20b"},{"id":"text-embedding-3"},{"id":"models/gemini-2.5-flash"}]}""");
        Assert.Equal(["gemini-2.5-flash", "llama-3.3-70b", "openai/gpt-oss-20b"], SpinoProviders.ReadModels(listed.RootElement));
    }
}

public sealed class SpinoOpenCodeTests
{
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body, string? Auth)> Seen { get; } = [];
        public string Answer { get; set; } = """{"info":{"role":"assistant"},"parts":[{"type":"step-start"},{"type":"text","text":"{\"say\":\"تمام\",\"calls\":[]}"}]}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Seen) Seen.Add((request.Method, request.RequestUri!.AbsolutePath, body, request.Headers.Authorization?.ToString()));
            var path = request.RequestUri!.AbsolutePath;
            var json = request.Method == HttpMethod.Post && path == "/session" ? """{"id":"ses_1"}""" : path.EndsWith("/message", StringComparison.Ordinal) ? Answer : "true";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Each_turn_is_one_call_to_Spinos_own_agent_with_every_tool_off_and_the_session_is_deleted()
    {
        var fake = new FakeServer();
        await using var server = SpinoOpenCode.Attached(new Uri("http://127.0.0.1:4096/"), "secret", fake);
        var text = await server.AskAsync("opencode/deepseek-v4.1-flash-free", "SYSTEM", "افتح الرسام", default);
        Assert.Equal("{\"say\":\"تمام\",\"calls\":[]}", text);
        for (var i = 0; i < 50 && fake.Seen.Count < 3; i++) await Task.Delay(20);
        Assert.All(fake.Seen, seen => Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:secret")), seen.Auth));
        var message = fake.Seen.Single(seen => seen.Path == "/session/ses_1/message");
        using var body = JsonDocument.Parse(message.Body);
        Assert.Equal("spino", body.RootElement.GetProperty("agent").GetString());
        Assert.Equal("opencode", body.RootElement.GetProperty("model").GetProperty("providerID").GetString());
        Assert.Equal("deepseek-v4.1-flash-free", body.RootElement.GetProperty("model").GetProperty("modelID").GetString());
        Assert.Equal("SYSTEM", body.RootElement.GetProperty("system").GetString());
        Assert.False(body.RootElement.TryGetProperty("tools", out _));
        Assert.Contains(fake.Seen, seen => seen.Method == HttpMethod.Delete && seen.Path == "/session/ses_1");
    }

    [Fact]
    public void Spinos_agent_has_its_own_prompt_no_tools_and_no_plan_or_build_mode()
    {
        using var config = JsonDocument.Parse(SpinoOpenCode.Config());
        var agent = config.RootElement.GetProperty("agent").GetProperty("spino");
        Assert.Equal("primary", agent.GetProperty("mode").GetString());
        // OpenCode's own tools (shell, files, web) are all off; only Spino's computer-control tools are given.
        foreach (var builtIn in new[] { "bash", "edit", "write", "read", "webfetch", "task" })
            Assert.False(agent.GetProperty("tools").GetProperty(builtIn).GetBoolean());
        Assert.Equal("deny", agent.GetProperty("permission").GetProperty("bash").GetString());
        Assert.Contains("Spino", agent.GetProperty("prompt").GetString());
        Assert.False(config.RootElement.TryGetProperty("default_agent", out _));
        Assert.DoesNotContain("plan", config.RootElement.GetRawText());
        Assert.False(config.RootElement.TryGetProperty("mcp", out _));
    }

    [Fact]
    public void TRex_s_OpenCode_route_gets_Spinos_tools_from_a_file_and_never_the_plan_agent()
    {
        using var box = new Sandbox("spino-opencode-route");
        var tools = new McpServerSpec("spino", "/opt/trex/trex", ["--trex-control-relay"],
            new Dictionary<string, string> { ["TREX_CONTROL_PIPE"] = "tc-x", [Trex.Core.Connections.TrexControlBridge.TokenVariable] = new string('a', 64) }) { ToolsPreApproved = true };
        var folder = Path.Combine(box.Root, "spino-brain");
        Directory.CreateDirectory(folder);
        var adapter = new OpenCodeAdapter(new Trex.Core.Runtime.ProcessRunner(box.Platform), box.Platform);
        var spec = SpinoBrains.ForAdapter(adapter, tools, folder, Path.Combine(box.Root, "spino-control"))!;
        Assert.True(File.Exists(spec.ConfigFile));
        using (var file = JsonDocument.Parse(File.ReadAllText(spec.ConfigFile)))
        {
            var entry = file.RootElement.GetProperty("mcp").GetProperty("spino");
            Assert.Equal("/opt/trex/trex", entry.GetProperty("command")[0].GetString());
            // The token is in a file of its own, not in the settings.
            Assert.DoesNotContain(new string('a', 64), file.RootElement.GetRawText());
        }
        var arguments = OpenCodeAdapter.BuildArguments(SpinoBrains.Invocation(folder, "S", "T", "omniroute/best-free", spec));
        Assert.DoesNotContain("plan", arguments);
        // Without Spino's tools it would have been the plan agent: the cause of "I'm in plan mode".
        Assert.Contains("plan", OpenCodeAdapter.BuildArguments(SpinoBrains.Invocation(folder, "S", "T", "omniroute/best-free", tools)));
    }

    [Fact]
    public void OpenCode_s_silent_retries_and_logged_model_errors_are_read()
    {
        Assert.Equal("Combo has no executable targets", SpinoOpenCode.RetryMessage("""{"ses_1":{"type":"retry","attempt":1,"message":"Combo has no executable targets","next":1}}""", "ses_1"));
        Assert.Null(SpinoOpenCode.RetryMessage("""{"ses_1":{"type":"busy"}}""", "ses_1"));
        Assert.Null(SpinoOpenCode.RetryMessage("""{"ses_2":{"type":"retry","message":"x"}}""", "ses_1"));
        Assert.Equal("Cannot connect to API: ECONNREFUSED", SpinoOpenCode.StreamError(
            "timestamp=1 level=ERROR run=a message=\"stream error\" providerID=x error.error=\"AI_APICallError: Cannot connect to API: ECONNREFUSED (cause: TypeError: x)\""));
        Assert.Null(SpinoOpenCode.StreamError("timestamp=1 level=ERROR message=\"Failed to fetch models.dev\""));
    }

    [Fact]
    public void Spinos_tools_are_an_MCP_server_OpenCode_starts_with_the_agent()
    {
        var tools = new McpServerSpec("spino", "/opt/trex/trex", ["--trex-control-relay"], new Dictionary<string, string> { ["TREX_CONTROL_PIPE"] = "p" });
        using var config = JsonDocument.Parse(SpinoOpenCode.Config(tools));
        var server = config.RootElement.GetProperty("mcp").GetProperty("spino");
        Assert.Equal("local", server.GetProperty("type").GetString());
        Assert.Equal(["/opt/trex/trex", "--trex-control-relay"], server.GetProperty("command").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal("p", server.GetProperty("environment").GetProperty("TREX_CONTROL_PIPE").GetString());
        Assert.True(server.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void A_model_error_is_reported_with_its_message()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SpinoOpenCode.ReadText("""{"info":{"error":{"name":"APIError","data":{"message":"rate limited"}}},"parts":[]}"""));
        Assert.Contains("rate limited", error.Message);
        Assert.Equal(("opencode", "big-pickle"), SpinoOpenCode.SplitModel("big-pickle"));
        Assert.Equal(("openrouter", "openai/gpt-oss-20b"), SpinoOpenCode.SplitModel("openrouter/openai/gpt-oss-20b"));
    }

    /// <summary>An "opencode" that fails the way it did on a real PC: exits 1 at once and says why on its error stream.</summary>
    private static string BrokenOpenCode(string folder)
    {
        Directory.CreateDirectory(folder);
        var script = Path.Combine(folder, "opencode");
        File.WriteAllText(script, "#!/bin/sh\necho started >> \"" + Path.Combine(folder, "starts.txt") + "\"\necho 'Error: Configuration is invalid: Unrecognized key \"tools\"' >&2\nexit 1\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    [Fact]
    public async Task When_Spinos_own_server_cannot_start_the_request_goes_through_TRex_s_OpenCode_route_once_and_for_all()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Path.Combine(Path.GetTempPath(), "spino-broken-" + Guid.NewGuid().ToString("N"));
        await using var server = new SpinoOpenCode(BrokenOpenCode(folder), Path.Combine(folder, "work"));
        var asked = new List<string>();
        Task<string> ViaTrex(string system, string text, CancellationToken _) { asked.Add(system + "|" + text); return Task.FromResult("""{"say":"hi","calls":[]}"""); }
        Assert.Equal("""{"say":"hi","calls":[]}""", await server.AskAsync("opencode/nova", "SYSTEM", "hello", default, ViaTrex));
        Assert.Equal("trex", server.LastRoute);
        Assert.Equal(["SYSTEM|hello"], asked);
        // The next request doesn't wait for a server or a run that already failed.
        var tries = File.ReadAllLines(Path.Combine(folder, "starts.txt")).Length;
        await server.AskAsync("opencode/nova", "SYSTEM", "again", default, ViaTrex);
        Assert.Equal(tries, File.ReadAllLines(Path.Combine(folder, "starts.txt")).Length);
    }

    [Fact]
    public async Task A_server_that_stops_while_starting_says_what_OpenCode_printed()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Path.Combine(Path.GetTempPath(), "spino-broken-" + Guid.NewGuid().ToString("N"));
        await using var server = new SpinoOpenCode(BrokenOpenCode(folder), Path.Combine(folder, "work"));
        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => server.StartAsync(default));
        Assert.Contains("exit code 1", problem.Message);
        Assert.Contains("Unrecognized key", problem.Message);
    }

    [Fact]
    public async Task OpenCode_2_skips_the_server_and_its_runs_keep_Spinos_settings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spino-v2-" + Guid.NewGuid().ToString("N"));
        if (!OperatingSystem.IsWindows())
        {
            await using var server = new SpinoOpenCode(BrokenOpenCode(folder), Path.Combine(folder, "work"), major: 2);
            Assert.Equal("ok", await server.AskAsync("opencode/x", "S", "T", default, (_, _, _) => Task.FromResult("ok")));
            // One try: the run (no server first), and when OpenCode won't start, T-Rex's way of running it.
            Assert.Single(File.ReadAllLines(Path.Combine(folder, "starts.txt")));
            Assert.Equal("trex", server.LastRoute);
        }
        Assert.Equal(["run", "--format", "json", "--print-logs", "--log-level", "error", "--standalone", "--model", "opencode/x", "--agent", "spino"], SpinoOpenCode.RunArguments("opencode/x", 2));
        Assert.Equal(["run", "--format", "json", "--print-logs", "--log-level", "error", "--standalone", "--model", "anthropic/y", "--agent", "spino"], SpinoOpenCode.RunArguments("anthropic/y", 2));
        Assert.Equal(["run", "--format", "json", "--print-logs", "--log-level", "ERROR", "--model", "anthropic/y", "--agent", "spino"], SpinoOpenCode.RunArguments("anthropic/y", 1));
    }

    [Fact]
    public void An_OpenCode_runs_events_give_its_text_or_its_error()
    {
        var events = """
            {"type":"step_start","part":{"type":"step-start"}}
            {"type":"text","part":{"type":"text","text":"{\"say\":\"تمام\"}"}}
            {"type":"step_finish","part":{"type":"step-finish"}}
            """;
        Assert.Equal(("{\"say\":\"تمام\"}", ""), SpinoOpenCode.ReadRun(events));
        var failed = """{"type":"error","error":{"name":"UnknownError","data":{"message":"Unexpected server error."}}}""";
        Assert.Equal(("", "Unexpected server error."), SpinoOpenCode.ReadRun(failed));
    }

    /// <summary>
    /// Against a real OpenCode (TREX_TEST_OPENCODE and TREX_TEST_OPENCODE_MODEL): T-Rex's own OpenCode route, called the way Spino calls it
    /// when its server can't run, gives back the model's text.
    /// </summary>
    [Fact]
    public async Task A_real_OpenCode_answers_through_TRex_s_own_route()
    {
        if (Environment.GetEnvironmentVariable("TREX_TEST_OPENCODE") is not { Length: > 0 } executable
            || Environment.GetEnvironmentVariable("TREX_TEST_OPENCODE_MODEL") is not { Length: > 0 } model) return;
        using var box = new Sandbox("spino-trex-route");
        var platform = box.Platform;
        var adapter = new Trex.Core.Agents.OpenCodeAdapter(new Trex.Core.Runtime.ProcessRunner(platform), platform);
        var detection = new Trex.Core.Agents.AgentDetection { Id = adapter.Id, Name = adapter.Name, Path = executable, Status = Trex.Core.Agents.AgentStatus.Supported };
        var folder = Path.Combine(Path.GetTempPath(), "spino-trex-route-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await adapter.RunAsync(detection, new Trex.Core.Agents.AgentInvocation
        {
            Prompt = "Answer only with JSON.\n\nhi", WorkingDirectory = folder, Model = model, Label = "Spino",
            AllowWrites = false, WritesSwitchedOff = true, AllowCommands = false, CommandsSwitchedOff = true, McpSwitchedOff = true,
            AllowNetwork = false, SubagentsEnabled = false, Timeout = TimeSpan.FromSeconds(90),
        }, default);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "spino-opencode-times.txt"), $"trex route {clock.ElapsedMilliseconds} ms: {result.Outcome} {result.Text}\n");
        Assert.Equal(Trex.Core.Agents.RunOutcome.Ok, result.Outcome);
        Assert.NotEqual("", result.Text.Trim());
    }

    /// <summary>Against a real OpenCode (set TREX_TEST_OPENCODE to its path and point its config at a model): starts the server and times turns.</summary>
    [Fact]
    public async Task A_real_OpenCode_server_answers_quickly_once_it_is_up()
    {
        if (Environment.GetEnvironmentVariable("TREX_TEST_OPENCODE") is not { Length: > 0 } executable
            || Environment.GetEnvironmentVariable("TREX_TEST_OPENCODE_MODEL") is not { Length: > 0 } model) return;
        await using var server = new SpinoOpenCode(executable, Path.Combine(Path.GetTempPath(), "spino-oc-" + Guid.NewGuid().ToString("N")));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await server.StartAsync(default);
        var started = clock.ElapsedMilliseconds;
        var times = new List<long>();
        for (var i = 0; i < 4; i++)
        {
            clock.Restart();
            var text = await server.AskAsync(model, "Answer with JSON.", "hi " + i, default);
            times.Add(clock.ElapsedMilliseconds);
            Assert.NotEqual("", text);
        }
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "spino-opencode-times.txt"), $"start {started} ms, turns {string.Join(", ", times)} ms\n");
    }
}

public sealed class SpinoTraceTests
{
    [Fact]
    public void A_drawing_path_a_click_and_a_quick_commands_steps_are_all_read()
    {
        var drawing = JsonSerializer.SerializeToElement(new { ok = true, path = new[] { new[] { 10, 20 }, new[] { 30, 40 } }, used_your_mouse = false });
        Assert.Equal([(10, 20), (30, 40)], SpinoTrace.Points(drawing));
        Assert.False(SpinoTrace.UsedYourMouse(drawing));

        var click = JsonSerializer.SerializeToElement(new { ok = true, at = new[] { 5.4, 6.6 }, used_your_mouse = true });
        Assert.Equal([(5, 7)], SpinoTrace.Points(click));
        Assert.True(SpinoTrace.UsedYourMouse(click));

        var command = JsonSerializer.SerializeToElement(new
        {
            ok = true, reply = "تمام",
            steps = new object[] { new { action = "open_app", name = "paint" }, new { action = "draw", trace = new[] { new[] { 1, 2 } } }, new { action = "click_control", at = new[] { 3, 4 } } },
        });
        Assert.Equal([(1, 2), (3, 4)], SpinoTrace.Points(command));
    }

    [Fact]
    public void An_answer_that_says_nothing_about_where_gives_no_points()
    {
        Assert.Empty(SpinoTrace.Points(JsonSerializer.SerializeToElement(new { ok = true, path = "x", at = new[] { 1 } })));
        Assert.Empty(SpinoTrace.Points(JsonSerializer.SerializeToElement("text")));
    }
}
