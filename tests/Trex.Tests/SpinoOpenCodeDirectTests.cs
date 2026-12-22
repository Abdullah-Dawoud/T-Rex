using System.Text.Json;
using Trex.Core.Spino;
using Xunit;

namespace Trex.Tests;

public sealed class SpinoOpenCodeDirectTests
{
    private static string Folder() => Directory.CreateTempSubdirectory("spino-oc-direct-").FullName;

    [Fact]
    public void A_service_set_up_in_OpenCode_is_reached_directly_with_its_address_model_and_key()
    {
        var folder = Folder();
        var config = Path.Combine(folder, "opencode.jsonc");
        Environment.SetEnvironmentVariable("SPINO_TEST_KEY", "secret-1");
        File.WriteAllText(config, """
            {
              // the person's own provider
              "provider": {
                "cfp": {
                  "npm": "@ai-sdk/openai-compatible",
                  "name": "My provider",
                  "options": { "baseURL": "https://example.test/v1/", "apiKey": "{env:SPINO_TEST_KEY}" },
                  "models": { "openai/gpt-oss-20b": { "id": "@cf/openai/gpt-oss-20b" } },
                },
                "keyed": { "options": { "baseURL": "http://127.0.0.1:9/v1" } },
                "other": { "npm": "@ai-sdk/anthropic", "options": { "baseURL": "https://x.test" } }
              }
            }
            """);
        var auth = Path.Combine(folder, "auth.json");
        File.WriteAllText(auth, """{"keyed": {"type": "api", "key": "saved-2"}}""");

        var (endpoint, why) = SpinoOpenCodeDirect.Resolve("cfp/openai/gpt-oss-20b", [config], auth);
        Assert.Equal("", why);
        Assert.Equal("https://example.test/v1", endpoint!.BaseUrl);
        Assert.Equal("@cf/openai/gpt-oss-20b", endpoint.Model);
        Assert.Equal("secret-1", endpoint.ApiKey);
        Assert.Equal("My provider", endpoint.Name);

        var (saved, _) = SpinoOpenCodeDirect.Resolve("keyed/some-model", [config], auth);
        Assert.Equal("saved-2", saved!.ApiKey);
        Assert.Equal("some-model", saved.Model);

        Assert.Null(SpinoOpenCodeDirect.Resolve("other/m", [config], auth).Endpoint);
        Assert.Null(SpinoOpenCodeDirect.Resolve("opencode/big-pickle", [config], auth).Endpoint);
        Assert.Contains("isn't in OpenCode's settings", SpinoOpenCodeDirect.Resolve("missing/m", [config], auth).Why);
    }

    private sealed class RecordingTools : ISpinoTools
    {
        public List<string> Calls { get; } = [];

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(tool);
            return Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true }));
        }

        public Task<IReadOnlyList<Trex.Core.Connections.McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Trex.Core.Connections.McpToolDescription>>(
                [new("open_app", "Opens an app.", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
                 new("read_screen_text", "Reads the text on the screen.", """{"type":"object","properties":{}}""")]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>With a real OpenAI-compatible service (SPINO_E2E_COMPATIBLE names its address): Spino's own loop calls the tool.</summary>
    [Fact]
    public async Task Spino_acts_through_an_OpenCode_service_directly()
    {
        var address = Environment.GetEnvironmentVariable("SPINO_E2E_COMPATIBLE");
        if (string.IsNullOrEmpty(address)) return;
        var folder = Folder();
        var config = Path.Combine(folder, "opencode.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { provider = new { cfp = new { npm = "@ai-sdk/openai-compatible", options = new { baseURL = address, apiKey = "k-1" } } } }));
        var (endpoint, why) = SpinoOpenCodeDirect.Resolve("cfp/fast-1", [config], Path.Combine(folder, "none.json"));
        Assert.True(endpoint is not null, why);
        var tools = new RecordingTools();
        var model = new SpinoDirectThinker(tools, endpoint!, "test", "ar-en");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var answer = await model.RunAsync("افتح الرسام", [], null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains("open_app", tools.Calls);
        Console.WriteLine($"direct: {clock.ElapsedMilliseconds} ms, native tools={model.CallsTools}, reply={answer.Reply}, note={answer.Note}");
    }

    /// <summary>
    /// A service that drops both tools and the system message (SPINO_E2E_REFUSER names its address): the model only sees the person's
    /// turn, so the instructions travel there, and a first answer in plain words ("I can't read your screen") is never the answer.
    /// </summary>
    [Fact]
    public async Task A_model_that_only_sees_the_persons_turn_still_reads_the_screen()
    {
        var address = Environment.GetEnvironmentVariable("SPINO_E2E_REFUSER");
        if (string.IsNullOrEmpty(address)) return;
        var folder = Folder();
        var config = Path.Combine(folder, "opencode.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { provider = new { omni = new { npm = "@ai-sdk/openai-compatible", options = new { baseURL = address } } } }));
        var (endpoint, why) = SpinoOpenCodeDirect.Resolve("omni/small", [config], Path.Combine(folder, "none.json"));
        Assert.True(endpoint is not null, why);
        var tools = new RecordingTools();
        var model = new SpinoDirectThinker(tools, endpoint!, "test", "ar-en");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hi = await model.RunAsync("hi", [], null, default);
        Assert.False(hi.Failed, hi.Error);
        Assert.Empty(tools.Calls);
        var answer = await model.RunAsync("ايه اللي على الشاشة؟", [], null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains("read_screen_text", tools.Calls);
        Assert.DoesNotContain("can't", answer.Reply);
        Console.WriteLine($"refuser: {clock.ElapsedMilliseconds} ms, hi={hi.Reply}, reply={answer.Reply}");
    }

    /// <summary>A service that caps the prompt below what Spino keeps to (SPINO_E2E_TIGHT): told "too long", Spino fits and asks again.</summary>
    [Fact]
    public async Task A_service_that_takes_only_a_short_prompt_still_answers_and_acts()
    {
        var address = Environment.GetEnvironmentVariable("SPINO_E2E_TIGHT");
        if (string.IsNullOrEmpty(address)) return;
        var folder = Folder();
        var config = Path.Combine(folder, "opencode.json");
        File.WriteAllText(config, JsonSerializer.Serialize(new { provider = new { tight = new { npm = "@ai-sdk/openai-compatible", options = new { baseURL = address } } } }));
        var (endpoint, why) = SpinoOpenCodeDirect.Resolve("tight/small", [config], Path.Combine(folder, "none.json"));
        Assert.True(endpoint is not null, why);
        var tools = new RecordingTools();
        var model = new SpinoDirectThinker(tools, endpoint!, "test", "ar-en");
        var history = Enumerable.Range(0, 8).Select(i => new SpinoChatLine(i % 2 == 0, new string('x', 900))).ToList();
        var hi = await model.RunAsync("hi", history, null, default);
        Assert.False(hi.Failed, hi.Error);
        var answer = await model.RunAsync("ايه اللي على الشاشة؟", history, null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains("read_screen_text", tools.Calls);
    }

    [Fact]
    public void A_too_long_refusal_names_the_services_limit()
    {
        Assert.Equal(6000, SpinoPromptTooLongException.From("s", """{"error":{"message":"[502]: Prompt too long (max 6000 characters)."}}""")!.Limit);
        Assert.Equal(24000, SpinoPromptTooLongException.From("s", "This model's maximum context length is 8000 tokens")!.Limit);
        Assert.Null(SpinoPromptTooLongException.From("s", "Invalid API key"));
    }

    [Fact]
    public void A_prompt_cut_to_fit_keeps_the_latest_talk_and_results()
    {
        var history = Enumerable.Range(0, 8).Select(i => new SpinoChatLine(i % 2 == 0, "line " + i + new string('x', 900))).ToList();
        var message = SpinoOpenCodeThinker.FitMessage(history, "now", new string('r', 5000) + "LAST", 2000);
        Assert.True(message.Length <= 2000, message.Length.ToString());
        Assert.Contains("line 7", message);
        Assert.Contains("LAST", message);
        Assert.Contains("now", message);
    }
}

public sealed class SpinoOpenCodeErrorTests
{
    [Fact]
    public void OpenCodes_own_error_log_lines_give_the_reason_a_run_failed()
    {
        var logged = "timestamp=2026-12-20T21:36:51Z level=INFO message=start\n" +
            "timestamp=2026-12-20T21:36:51Z level=ERROR message=process session.id=s error=\"Model not found: opencode/x\" stack=undefined\n";
        Assert.Equal("Model not found: opencode/x", Trex.Core.Spino.SpinoOpenCode.LoggedError(logged));
        Assert.Equal("", Trex.Core.Spino.SpinoOpenCode.LoggedError("timestamp=1 level=INFO message=ok\n"));
    }
}

public sealed class SpinoTalkOverTests
{
    [Fact]
    public void Noise_and_Spinos_own_voice_never_stop_it_but_the_person_talking_does()
    {
        var now = new DateTime(2026, 12, 20, 22, 0, 0, DateTimeKind.Utc);
        var guard = new Trex.Core.Spino.SpinoHearingGuard { Now = () => now };
        guard.Spoke("فتحت الرسام ورسمت بطة صفراء في النص");
        Assert.False(guard.IsTalkingOver("فتحت الرسام"));          // its own words heard back
        Assert.False(guard.IsTalkingOver("ه"));                     // a noise the recogniser turned into a letter
        Assert.False(guard.IsTalkingOver("آه يا"));                 // a short burst: not yet
        now = now.AddMilliseconds(200);
        Assert.False(guard.IsTalkingOver("آه يا"));
        Assert.True(guard.IsTalkingOver("استنى خلي القلم أتخن"));  // the person talking over it
        Assert.True(guard.IsTalkingOver("لا استنى", final: true));
        // A couple of words that keep coming for half a second count too.
        var later = new Trex.Core.Spino.SpinoHearingGuard { Now = () => now };
        Assert.False(later.IsTalkingOver("stop it"));
        now = now.AddMilliseconds(500);
        Assert.True(later.IsTalkingOver("stop it"));
    }
}
