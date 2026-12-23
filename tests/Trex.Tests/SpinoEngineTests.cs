using System.Text.Encodings.Web;
using System.Text.Json;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino: Spino's brain. The chosen model answers every request; nothing is ready-made; a message is sent only on a yes.</summary>
public sealed class SpinoEngineTests
{
    private sealed class FakeTools : ISpinoTools
    {
        public readonly List<(string Tool, string Arguments)> Calls = [];
        public Func<string, string, object> Answer = (_, _) => new { ok = true, reply = "" };
        public Exception? Throw;

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            if (Throw is not null) throw Throw;
            var json = JsonSerializer.Serialize(arguments, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Calls.Add((tool, json));
            return Task.FromResult(JsonSerializer.SerializeToElement(Answer(tool, json)));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A model that runs the given tool calls and says the given words.</summary>
    private sealed class FakeThinker(ISpinoTools tools, params (string Tool, object Args)[] calls) : ISpinoThinker
    {
        public string Words { get; set; } = "تمام";
        public string Handoff { get; set; } = "";
        public readonly List<string> Asked = [];
        public string Label => "fake";
        public Action<string, JsonElement>? ToolStarting { get; set; }
        public Action<SpinoToolRun>? ToolFinished { get; set; }

        public async Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
        {
            Asked.Add(said);
            var runs = new List<SpinoToolRun>();
            foreach (var (tool, args) in calls)
                runs.Add(new SpinoToolRun(tool, JsonSerializer.SerializeToElement(args), await tools.CallAsync(tool, args, cancellationToken), 0));
            speak?.Invoke(Words);
            return new SpinoModelResult(Words, runs, 1, runs.Count > 0 ? 1 : -1, 2, Handoff);
        }

        public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("words about " + said);
    }

    [Fact]
    public async Task Every_request_goes_to_the_model_and_nothing_is_ready_made()
    {
        var tools = new FakeTools { Answer = (_, _) => new { ok = true } };
        var model = new FakeThinker(tools, ("open_app", new { name = "chrome" })) { Words = "فتحتلك كروم." };
        var turn = await new SpinoEngine(tools) { Model = model }.HandleAsync("افتح كروم", default);
        Assert.Equal(["افتح كروم"], model.Asked);
        Assert.Equal(["open_app"], tools.Calls.Select(call => call.Tool));
        Assert.Equal("فتحتلك كروم.", turn.Reply);
        Assert.True(turn.AskedModel);
        // A greeting is the model's too: no fixed line answers it.
        var hello = await new SpinoEngine(tools) { Model = new FakeThinker(tools) { Words = "أهلًا يا عبدالله" } }.HandleAsync("أهلا", default);
        Assert.Equal("أهلًا يا عبدالله", hello.Reply);
    }

    [Fact]
    public async Task A_drafted_message_waits_and_is_sent_only_by_confirm()
    {
        var tools = new FakeTools
        {
            Answer = (tool, _) => tool == "spino_confirm_send" ? new { ok = true, sent = true }
                : (object)new { ok = true, needs_confirmation = new { to = "ماما", text = "أنا جاي" } },
        };
        var engine = new SpinoEngine(tools) { Model = new FakeThinker(tools, ("whatsapp_draft", new { contact = "ماما", text = "أنا جاي" })) };
        var turn = await engine.HandleAsync("ابعت لماما إني جاي", default);
        Assert.Equal(new SpinoPendingMessage("ماما", "أنا جاي"), turn.Pending);
        Assert.DoesNotContain(tools.Calls, call => call.Tool == "spino_confirm_send");

        var sent = await engine.ConfirmAsync(default);
        Assert.True(sent.Sent);
        Assert.Null(engine.Pending);
        Assert.Equal(("spino_confirm_send", "{\"to\":\"ماما\",\"text\":\"أنا جاي\"}"), tools.Calls[^1]);   // exactly the message on the card
        Assert.Equal("words about Send it to ماما", sent.Reply);   // the model's words, not a fixed line
    }

    [Fact]
    public async Task A_refused_send_keeps_the_message_waiting()
    {
        var tools = new FakeTools
        {
            Answer = (tool, _) => tool == "spino_confirm_send" ? new { ok = false, sent = false }
                : (object)new { ok = true, needs_confirmation = new { to = "ماما", text = "هاي" } },
        };
        var engine = new SpinoEngine(tools) { Model = new FakeThinker(tools, ("whatsapp_draft", new { contact = "ماما", text = "هاي" })) };
        await engine.HandleAsync("ابعت لماما هاي", default);
        var turn = await engine.ConfirmAsync(default);
        Assert.False(turn.Sent);
        Assert.NotNull(engine.Pending);
    }

    [Fact]
    public async Task A_message_left_waiting_too_long_is_forgotten()
    {
        var tools = new FakeTools { Answer = (_, _) => new { ok = true, needs_confirmation = new { to = "ماما", text = "هاي" } } };
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var engine = new SpinoEngine(tools) { Now = () => now, Model = new FakeThinker(tools, ("whatsapp_draft", new { contact = "ماما", text = "هاي" })) };
        await engine.HandleAsync("ابعت لماما هاي", default);
        Assert.NotNull(engine.Pending);
        now += SpinoEngine.PendingLifetime + TimeSpan.FromSeconds(1);
        Assert.Null(engine.Pending);
        Assert.False((await engine.ConfirmAsync(default)).Sent);
        Assert.DoesNotContain(tools.Calls, call => call.Tool == "spino_confirm_send");
    }

    [Fact]
    public async Task A_message_drafted_by_a_step_of_several_shows_at_once_and_its_yes_is_for_it_alone()
    {
        var tools = new FakeTools { Answer = (tool, _) => tool == "spino_confirm_send" ? new { ok = false, sent = false, error = "another one" } : (object)new { ok = true } };
        var engine = new SpinoEngine(tools);
        Assert.False(engine.Drafted(JsonSerializer.SerializeToElement(new { ok = true })));
        Assert.True(engine.Drafted(JsonSerializer.SerializeToElement(new { ok = true, steps = new object[] { new { @do = "open_app" }, new { needs_confirmation = new { to = "Sara", text = "hi" } } } })));
        Assert.Equal(new SpinoPendingMessage("Sara", "hi"), engine.Pending);
        // While a request runs its model isn't asked for words: only what the tools say.
        var refused = await engine.ConfirmAsync(default, words: false);
        Assert.False(refused.Sent);
        Assert.Equal("another one", refused.Reply);
        Assert.NotNull(engine.Pending);
    }

    [Fact]
    public async Task A_tool_that_fails_is_not_run_again_and_a_stop_reaches_one_that_has_not_begun()
    {
        using var box = new Sandbox("spino-fails");
        var log = Path.Combine(box.Root, "calls.txt");
        var spec = new Trex.Core.Agents.McpServerSpec("spino", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_MODE"] = "tool-error", ["FAKE_MCP_CALL_LOG"] = log });
        await using var tools = new McpSpinoTools(box.Platform, new Trex.Core.Runtime.ProcessRunner(box.Platform), spec);
        var failed = await tools.CallAsync("list_items", new { }, default);
        Assert.False(failed.GetProperty("ok").GetBoolean());
        Assert.Equal("not signed in", failed.GetProperty("error").GetString());
        Assert.Single(File.ReadAllLines(log));

        spec = spec with { SecretEnvironment = new Dictionary<string, string>(spec.SecretEnvironment) { ["FAKE_MCP_MODE"] = "slow-initialize" } };
        await using var starting = new McpSpinoTools(box.Platform, new Trex.Core.Runtime.ProcessRunner(box.Platform), spec);
        var call = starting.CallAsync("list_items", new { }, default);
        await Task.Delay(200);
        starting.Stop();
        await Assert.ThrowsAsync<IOException>(() => call);
        Assert.Single(File.ReadAllLines(log));
    }

    [Fact]
    public async Task Cancel_drops_the_message_here_and_in_the_tools()
    {
        var tools = new FakeTools { Answer = (_, _) => new { ok = true, needs_confirmation = new { to = "ماما", text = "هاي" } } };
        var engine = new SpinoEngine(tools) { Model = new FakeThinker(tools, ("whatsapp_draft", new { contact = "ماما", text = "هاي" })) };
        await engine.HandleAsync("ابعت لماما هاي", default);
        await engine.CancelAsync(default);
        Assert.Null(engine.Pending);
        Assert.Equal("spino_cancel_send", tools.Calls[^1].Tool);
    }

    [Fact]
    public async Task A_model_can_never_send_a_message()
    {
        var tools = new FakeTools { Answer = (tool, _) => tool == "spino_confirm_send" ? new { ok = true, sent = true } : (object)new { ok = true, needs_confirmation = new { to = "ماما", text = "هاي" } } };
        // spino_confirm_send isn't among the tools a model is offered, so a model asking for it gets nothing run.
        Assert.DoesNotContain("spino_confirm_send", SpinoModel.Offered);
        var engine = new SpinoEngine(tools) { Model = new FakeThinker(tools, ("whatsapp_draft", new { contact = "ماما", text = "هاي" })) };
        var turn = await engine.HandleAsync("قول لماما هاي بسرعة", default);
        Assert.DoesNotContain(tools.Calls, call => call.Tool == "spino_confirm_send");
        Assert.False(turn.Sent);
        Assert.Equal(new SpinoPendingMessage("ماما", "هاي"), engine.Pending);
    }

    [Fact]
    public async Task Big_work_is_handed_to_T_Rex_by_the_model()
    {
        var tools = new FakeTools();
        var engine = new SpinoEngine(tools) { Model = new FakeThinker(tools) { Handoff = "build a todo app" } };
        var turn = await engine.HandleAsync("عايز تطبيق مهام", default);
        Assert.Equal("build a todo app", turn.Handoff);
        Assert.Empty(tools.Calls);
    }

    [Fact]
    public async Task Without_a_model_nothing_is_run_and_the_chat_says_to_choose_one()
    {
        var tools = new FakeTools();
        var turn = await new SpinoEngine(tools).HandleAsync("blah blah", default);
        Assert.False(turn.Ok);
        Assert.Contains("Choose one", turn.Reply);
        Assert.Empty(tools.Calls);
    }

    [Fact]
    public void The_reply_payload_is_read_from_the_text_block_or_structured_content()
    {
        var text = """{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"{\"ok\": true, \"reply\": \"الساعة 4\"}"}],"isError":false}}""";
        Assert.Equal("الساعة 4", SpinoReply.Payload(text).GetProperty("reply").GetString());
        var structured = """{"result":{"structuredContent":{"ok":true,"reply":"hi"},"content":[]}}""";
        Assert.Equal("hi", SpinoReply.Payload(structured).GetProperty("reply").GetString());
        var plain = """{"result":{"content":[{"type":"text","text":"just text"}]}}""";
        Assert.Equal("just text", SpinoReply.Payload(plain).GetProperty("reply").GetString());
    }

    [Fact]
    public void Spino_python_is_found_where_the_installer_puts_it()
    {
        var expected = Path.Combine("L", "Trex", "spino-tools", "venv", "Scripts", "python.exe");
        var earlier = Path.Combine("L", "Turbino", "spino-tools", "venv", "Scripts", "python.exe");
        Assert.Equal(expected, SpinoLocator.FindPython(name => name == "LOCALAPPDATA" ? "L" : null, path => path == expected || path == earlier));
        Assert.Equal(earlier, SpinoLocator.FindPython(name => name == "LOCALAPPDATA" ? "L" : null, path => path == earlier));
        Assert.Equal("custom", SpinoLocator.FindPython(name => name == "SPINO_PYTHON" ? "custom" : null, path => path == "custom"));
        Assert.Null(SpinoLocator.FindPython(_ => null, _ => false));
    }

    [Fact]
    public void The_python_inside_the_package_comes_first()
    {
        var bundled = SpinoLocator.BundledPython("App");
        Assert.Equal(Path.Combine("App", "spino", "python", OperatingSystem.IsWindows() ? "python.exe" : "python"), bundled);
        var venv = Path.Combine("L", "Trex", "spino-tools", "venv", "Scripts", "python.exe");
        Assert.Equal(bundled, SpinoLocator.FindPython(name => name == "LOCALAPPDATA" ? "L" : null, path => path == bundled || path == venv, "App"));
        Assert.Equal(venv, SpinoLocator.FindPython(name => name == "LOCALAPPDATA" ? "L" : null, path => path == venv, "App"));
    }

    [Fact]
    public void The_spec_starts_the_module_and_passes_the_country_code()
    {
        var spec = SpinoLocator.Spec("py", "+20");
        Assert.Equal(["-m", "spino_tools"], spec.Arguments);
        Assert.Equal("20", spec.SecretEnvironment["SPINO_DEFAULT_COUNTRY_CODE"]);
        Assert.Empty(SpinoLocator.Spec("py", "").SecretEnvironment);
    }

    [Fact]
    public void Run_from_a_checkout_spino_loads_its_tools_from_the_source_so_a_pull_always_reaches_it()
    {
        var source = SpinoLocator.SourceFolder();
        Assert.NotNull(source);                                            // the tests run from this repository's bin folder
        Assert.True(File.Exists(Path.Combine(source!, "spino_tools", "server.py")));
        Assert.Equal(source, SpinoLocator.Spec("py", "", source).SecretEnvironment["PYTHONPATH"]);
        Assert.Null(SpinoLocator.SourceFolder(Path.GetTempPath()));
    }
}

/// <summary>Talks to the real spino-tools over MCP stdio. Runs where SPINO_PYTHON names a Python with spino-tools installed.</summary>
public sealed class SpinoToolsLiveTests
{
    [Fact]
    public async Task The_real_tools_answer_a_command_over_stdio()
    {
        var python = Environment.GetEnvironmentVariable("SPINO_PYTHON");
        if (string.IsNullOrEmpty(python) || !File.Exists(python)) return; // not installed here
        using var box = new Sandbox("spino-live");
        await using var tools = new McpSpinoTools(box.Platform, new Trex.Core.Runtime.ProcessRunner(box.Platform), SpinoLocator.Spec(python, "20"));
        var listed = await tools.ListToolsAsync(default);
        Assert.Contains(listed, tool => tool.Name == "draw_strokes");
        Assert.DoesNotContain(listed, tool => tool.Name is "spino_command" or "draw_shape");
        var warm = System.Diagnostics.Stopwatch.StartNew();
        var identity = await tools.CallAsync("spino_identity", new { }, default);
        Assert.Equal("Spino", identity.GetProperty("call_me").GetString());
        Assert.True(warm.ElapsedMilliseconds < 1000, "A warm call took " + warm.ElapsedMilliseconds + " ms");
    }
}
