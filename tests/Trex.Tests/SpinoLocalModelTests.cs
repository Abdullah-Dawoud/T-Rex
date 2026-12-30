using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core.Connections;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino with a model that runs on this computer (Ollama), with the network and the tools faked.</summary>
public sealed class SpinoLocalModelTests
{
    private sealed class FakeTools : ISpinoTools
    {
        public readonly List<string> Calls = [];
        public object Answer = new { ok = true };

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(tool + " " + JsonSerializer.Serialize(arguments));
            return Task.FromResult(JsonSerializer.SerializeToElement(Answer));
        }

        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpToolDescription>>(
            [new("open_app", "Open an app", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""")]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeServer(string type, params string[] answers) : HttpMessageHandler
    {
        public readonly List<(string Path, JsonObject Body)> Requests = [];
        public int Refuse;
        private int _next;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Refuse-- > 0) throw new HttpRequestException("Connection refused");
            Requests.Add((request.RequestUri!.AbsolutePath, JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject()));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answers[Math.Min(_next++, answers.Length - 1)], Encoding.UTF8, type) };
        }
    }

    private const string Done = """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop","prompt_eval_count":7000,"eval_count":20}""";
    private static string Says(string text) => JsonSerializer.Serialize(new { message = new { role = "assistant", content = text }, done = false }) + "\n" + Done + "\n";
    private static string Opens(string app) => JsonSerializer.Serialize(new
    { message = new { role = "assistant", content = "", tool_calls = new[] { new { id = "call_1", function = new { name = "open_app", arguments = new { name = app } } } } }, done = false }) + "\n" + Done + "\n";

    private static FakeServer Ollama(params string[] answers) => new("application/x-ndjson", answers);
    private static SpinoEndpoint Here(string model = "some-model:4b") => new("ollama-local", "Ollama", "http://127.0.0.1:11434/v1", model, null);

    [Fact]
    public async Task A_model_on_this_computer_gets_room_for_the_whole_request_and_answers_without_a_thinking_pass()
    {
        var server = Ollama(Opens("paint"), Says("Opened it."));
        var tools = new FakeTools();
        var result = await new SpinoModel(tools, Here(), server) { Language = "en" }.RunAsync("open paint", [], null, default);

        Assert.Equal(["open_app {\"name\":\"paint\"}"], tools.Calls);
        Assert.Equal("Opened it.", result.Reply);
        Assert.False(result.Failed);
        var (path, body) = server.Requests[0];
        Assert.Equal("/api/chat", path);
        Assert.Equal(16_384, body["options"]!["num_ctx"]!.GetValue<int>());
        Assert.False(body["think"]!.GetValue<bool>());
        // What changes from one request to the next comes last, so the model doesn't read the long part again.
        var first = body["messages"]!.AsArray();
        Assert.DoesNotContain("Now: ", first[0]!["content"]!.GetValue<string>());
        Assert.StartsWith("(Now: ", first[^1]!["content"]!.GetValue<string>());
        Assert.EndsWith("open paint", first[^1]!["content"]!.GetValue<string>());
        // The next round carries the call and its result the way Ollama takes them.
        var second = server.Requests[1].Body["messages"]!.AsArray();
        Assert.Equal("paint", second[^2]!["tool_calls"]![0]!["function"]!["arguments"]!["name"]!.GetValue<string>());
        Assert.Equal("open_app", second[^1]!["tool_name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ollama_is_started_when_it_is_not_running_and_the_request_goes_on()
    {
        var server = Ollama(Says("Hello."));
        server.Refuse = 1;
        var started = 0;
        var model = new SpinoModel(new FakeTools(), Here(), server) { StartLocalServer = _ => { started++; return Task.CompletedTask; } };
        Assert.Equal("Hello.", (await model.RunAsync("hi", [], null, default)).Reply);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task What_Ollama_refuses_is_said_plainly()
    {
        var result = await new SpinoModel(new FakeTools(), Here(), Ollama("""{"error":"model needs more memory"}""")).RunAsync("hi", [], null, default);
        Assert.True(result.Failed);
        Assert.Contains("more memory", result.Error);
    }

    [Theory]
    [InlineData("groq", "https://api.groq.com/openai/v1", "some-model")]
    [InlineData("lmstudio-local", "http://127.0.0.1:1234/v1", "some-model")]
    [InlineData("ollama-local", "http://127.0.0.1:11434/v1", "glm-5.3:cloud")]
    public async Task Every_other_service_is_asked_exactly_as_before(string provider, string address, string name)
    {
        var chunk = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = "Hello." }, finish_reason = "stop" } } });
        var server = new FakeServer("text/event-stream", "data: " + chunk + "\n\ndata: [DONE]\n\n");
        await new SpinoModel(new FakeTools(), new SpinoEndpoint(provider, provider, address, name, "key"), server).RunAsync("hi", [], null, default);
        var (path, body) = server.Requests[0];
        Assert.EndsWith("/v1/chat/completions", path);
        Assert.Equal(["max_tokens", "messages", "model", "stream", "stream_options", "temperature", "tool_choice", "tools"], body.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        var messages = body["messages"]!.AsArray();
        Assert.Contains("Now: ", messages[0]!["content"]!.GetValue<string>());
        Assert.Equal("hi", messages[^1]!["content"]!.GetValue<string>());
    }

    private static SpinoChatLine Opened(string app) => new(false, "It is open.\n" + SpinoNotes.Of("open_app: " + app))
    { Calls = SpinoNotes.CallsOf([new SpinoToolRun("open_app", JsonSerializer.SerializeToElement(new { name = app }), JsonSerializer.SerializeToElement(new { ok = true }), 0)]) };

    [Fact]
    public async Task What_was_done_before_goes_as_the_calls_it_was_and_never_as_words_of_the_model()
    {
        var server = Ollama(Says("Hello."));
        await new SpinoModel(new FakeTools(), Here(), server).RunAsync("hi", [new(true, "open paint"), Opened("paint")], null, default);
        var sent = server.Requests[0].Body["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "tool", "assistant", "user"], sent.Select(message => message!["role"]!.GetValue<string>()));
        Assert.Equal("paint", sent[2]!["tool_calls"]![0]!["function"]!["arguments"]!["name"]!.GetValue<string>());
        Assert.Equal("It is open.", sent[4]!["content"]!.GetValue<string>());
        Assert.DoesNotContain("[done:", string.Concat(sent.Skip(1).Select(message => message!["content"]?.GetValue<string>())));
    }

    [Fact]
    public async Task Another_service_gets_the_note_with_the_next_message_and_no_calls_it_did_not_make()
    {
        var chunk = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content = "Hello." }, finish_reason = "stop" } } });
        var server = new FakeServer("text/event-stream", "data: " + chunk + "\n\ndata: [DONE]\n\n");
        await new SpinoModel(new FakeTools(), new SpinoEndpoint("groq", "groq", "https://api.groq.com/openai/v1", "m", "key"), server)
            .RunAsync("hi", [new(true, "open paint"), Opened("paint")], null, default);
        var sent = server.Requests[0].Body["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "user"], sent.Select(message => message!["role"]!.GetValue<string>()));
        Assert.Equal("It is open.", sent[2]!["content"]!.GetValue<string>());
        Assert.Equal("[done: open_app: paint]\nhi", sent[3]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_step_only_written_down_as_done_is_never_said_and_is_then_really_taken()
    {
        var tools = new FakeTools();
        var heard = new List<string>();
        var result = await new SpinoModel(tools, Here(), Ollama(Says("Opened it. [done: open_app: paint]"), Opens("paint"), Says("It is open."))) { Language = "en" }
            .RunAsync("open paint", [], heard.Add, default);
        Assert.Equal(["open_app {\"name\":\"paint\"}"], tools.Calls);
        Assert.Equal("It is open.", result.Reply);
        Assert.DoesNotContain(heard, line => line.Contains("done:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Fine [1] and [draft]. [do", "Fine [1] and [draft]. [do")]
    [InlineData("Opened. [DONE: open_app]", "Opened. ")]
    [InlineData("[done: a]\n[done: b", "\n")]
    public void Streamed_words_lose_only_the_notes_however_they_are_cut(string text, string expected)
    {
        foreach (var size in new[] { 1, 3, 100 })
        {
            var passed = new StringBuilder();
            var filter = new SpinoNotes.Filter(part => passed.Append(part));
            foreach (var part in text.Chunk(size)) filter.Add(new string(part));
            filter.Flush();
            Assert.Equal(expected, passed.ToString());
        }
    }

    [Fact]
    public void A_long_job_keeps_the_request_and_the_newest_results_whole()
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = "rules" },
            new JsonObject { ["role"] = "user", ["content"] = "the whole job" },
        };
        for (var round = 0; round < 6; round++)
        {
            messages.Add(new JsonObject
            {
                ["role"] = "assistant", ["content"] = null,
                ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "c" + round, ["type"] = "function", ["function"] = new JsonObject { ["name"] = "screen_state", ["arguments"] = "{}" } }),
            });
            messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "c" + round, ["content"] = new string('x', 5000) });
        }
        var fitted = SpinoModel.LocalMessages(messages, 12_000);
        Assert.Equal(messages.Count, fitted.Count);
        Assert.Equal("the whole job", fitted[1]!["content"]!.GetValue<string>());
        Assert.Equal(5000, fitted[^1]!["content"]!.GetValue<string>().Length);
        Assert.True(fitted[3]!["content"]!.GetValue<string>().Length <= 201);
        Assert.True(fitted.Sum(message => message!["content"]!.GetValue<string>().Length) <= 12_000);
        // With room for all of it nothing is touched.
        Assert.All(SpinoModel.LocalMessages(messages, 100_000).Where(m => m!["role"]!.GetValue<string>() == "tool"), m => Assert.Equal(5000, m!["content"]!.GetValue<string>().Length));
    }

    [Theory]
    [InlineData(null, null, 16_384)]
    [InlineData(null, 262_144L, 16_384)]
    [InlineData(null, 8_192L, 8_192)]
    [InlineData(4_096, 262_144L, 8_192)]
    [InlineData(32_768, 262_144L, 32_768)]
    public void The_context_is_enough_for_a_request_and_never_more_than_the_model_has(int? chosen, long? most, int expected) =>
        Assert.Equal(expected, SpinoModel.ContextFor(chosen, most));
}
