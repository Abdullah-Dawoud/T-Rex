using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Spino;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// End to end with a real OpenCode: Spino's own agent (never "plan"), its tools served through <see cref="SpinoBridge"/> and the app's
/// relay, and a model that calls one. Runs only where SPINO_E2E_OPENCODE names an OpenCode and SPINO_E2E_MODEL a model it knows.
/// </summary>
public sealed class SpinoRealAgentTests
{
    private sealed class RecordingTools : ISpinoTools
    {
        public List<(string Tool, string Arguments)> Calls { get; } = [];

        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add((tool, arguments is JsonElement json ? json.GetRawText() : JsonSerializer.Serialize(arguments)));
            return Task.FromResult(JsonSerializer.SerializeToElement(new { ok = true, opened = "Paint" }));
        }

        public Task<IReadOnlyList<Trex.Core.Connections.McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Trex.Core.Connections.McpToolDescription>>(
            [
                new("open_app", "Opens an app on this computer by its name.", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
                new("type_text", "Types text where the cursor is.", """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
            ]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A tool run kept after its request has answered still reads (its arguments outlive the request's JSON).</summary>
    [Fact]
    public async Task A_tool_run_kept_after_its_request_still_reads_its_arguments()
    {
        SpinoBridge.ResetForTests();
        var bridge = await SpinoBridge.ForAsync(new RecordingTools(), default);
        var runs = new List<SpinoToolRun>();
        bridge.ToolFinished = run => { lock (runs) runs.Add(run); };
        var http = bridge.HttpSpec!;
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, http.Url)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"open_app","arguments":{"name":"paint"}}}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", http.SecretEnvironment[http.BearerEnvironmentVariable!]);
        using (var response = await client.SendAsync(request)) Assert.True(response.IsSuccessStatusCode);
        GC.Collect();
        Assert.Contains("paint", runs.Single().Arguments.GetRawText());
        Assert.Contains("ok", runs.Single().Result.GetRawText());
        bridge.ToolFinished = null;
    }

    [Fact]
    public async Task A_real_OpenCode_calls_Spinos_tools_through_its_own_agent_and_answers()
    {
        var openCode = Environment.GetEnvironmentVariable("SPINO_E2E_OPENCODE");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL");
        if (string.IsNullOrEmpty(openCode) || string.IsNullOrEmpty(model)) return;
        // The app itself relays the agent's calls; SPINO_E2E_RELAY names a built T-Rex (its trex or trex.exe).
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        Assert.Contains("open_app", bridge.Tools);
        // Both ways in: the app's own HTTP server, and OpenCode starting the app itself.
        Assert.NotNull(bridge.HttpSpec);
        foreach (var (spec, server) in new[] { (bridge.HttpSpec!, true), (bridge.HttpSpec!, false), (bridge.Spec, true), (bridge.Spec, false) })
        {
            lock (tools.Calls) tools.Calls.Clear();
            await using var openCodeHere = new SpinoOpenCode(openCode, Path.Combine(Path.GetTempPath(), "spino-e2e-" + Guid.NewGuid().ToString("N")),
                major: 0) { Tools = spec, ServerOffForTests = !server };
            var thinker = new SpinoToolThinker("OpenCode", (system, text, ct) => openCodeHere.AskAsync(model, system, text, ct), bridge);
            var result = await thinker.RunAsync("افتح الرسام", [], null, default);
            Assert.False(result.Failed, result.Error);
            Assert.Contains(tools.Calls, call => call.Tool == "open_app" && call.Arguments.Contains("paint", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(result.Tools, run => run.Name == "open_app");
            Assert.False(string.IsNullOrWhiteSpace(result.Reply));
            Assert.DoesNotContain("NO TOOLS", result.Reply);
            Assert.Equal(server ? "server" : "run", openCodeHere.LastRoute);
            if (server) Assert.True(openCodeHere.AnsweredWithTools, openCodeHere.ToolsStatus);
            Console.WriteLine($"route={openCodeHere.LastRoute} reply={result.Reply} firstAction={result.FirstActionMs}ms total={result.TotalMs}ms");
        }
    }

    /// <summary>
    /// The same with a real Claude Code, run the way Spino runs any agent (T-Rex's own adapter, Spino's invocation). Runs only where
    /// SPINO_E2E_CLAUDE names Claude Code and SPINO_E2E_MODEL a model its provider has.
    /// </summary>
    [Fact]
    public async Task A_real_Claude_Code_calls_Spinos_tools_and_answers()
    {
        var claude = Environment.GetEnvironmentVariable("SPINO_E2E_CLAUDE");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL") ?? "";
        if (string.IsNullOrEmpty(claude)) return;
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        using var box = new Sandbox("spino-claude-e2e");
        var adapter = new Trex.Core.Agents.ClaudeCodeAdapter(new Trex.Core.Runtime.ProcessRunner(box.Platform), box.Platform);
        Assert.True(SpinoBrains.CarriesToolsItself(adapter));
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Status = AgentStatus.Supported, Path = claude };
        var folder = Directory.CreateTempSubdirectory("spino-claude-").FullName;
        var thinker = new SpinoToolThinker("Claude Code", async (system, text, ct) =>
        {
            var result = await adapter.RunAsync(detection, SpinoBrains.Invocation(folder, system, text, model, SpinoBrains.ForAdapter(adapter, bridge.Spec, folder, Path.Combine(folder, "control"))), ct);
            Assert.True(result.Outcome == RunOutcome.Ok, result.Outcome + " " + result.Diagnostics);
            return result.Text;
        }, bridge);
        var answer = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains(tools.Calls, call => call.Tool == "open_app" && call.Arguments.Contains("paint", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrWhiteSpace(answer.Reply));
        Console.WriteLine($"claude reply={answer.Reply} firstAction={answer.FirstActionMs}ms total={answer.TotalMs}ms");
    }

    /// <summary>
    /// The same with a real Codex ('codex exec', which refuses any tool call that would need a prompt). Runs only where SPINO_E2E_CODEX
    /// names Codex and its own configuration points at a model.
    /// </summary>
    [Fact]
    public async Task A_real_Codex_calls_Spinos_tools_and_answers()
    {
        var codex = Environment.GetEnvironmentVariable("SPINO_E2E_CODEX");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL") ?? "";
        if (string.IsNullOrEmpty(codex)) return;
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        using var box = new Sandbox("spino-codex-e2e");
        var adapter = new Trex.Core.Agents.CodexAdapter(new Trex.Core.Runtime.ProcessRunner(box.Platform), box.Platform);
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Status = AgentStatus.Supported, Path = codex };
        var folder = Directory.CreateTempSubdirectory("spino-codex-").FullName;
        var thinker = new SpinoToolThinker("Codex", async (system, text, ct) =>
        {
            var result = await adapter.RunAsync(detection, SpinoBrains.Invocation(folder, system, text, model, SpinoBrains.ForAdapter(adapter, bridge.Spec, folder, Path.Combine(folder, "control"))), ct);
            Assert.True(result.Outcome == RunOutcome.Ok, result.Outcome + " " + result.Diagnostics);
            return result.Text;
        }, bridge);
        var answer = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains(tools.Calls, call => call.Tool == "open_app" && call.Arguments.Contains("paint", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"codex reply={answer.Reply} firstAction={answer.FirstActionMs}ms total={answer.TotalMs}ms");
    }

    /// <summary>The same with Codex kept running (its app server): every request after the first skips Codex's start-up.</summary>
    [Fact]
    public async Task A_kept_running_Codex_calls_Spinos_tools_request_after_request()
    {
        var codex = Environment.GetEnvironmentVariable("SPINO_E2E_CODEX");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL") ?? "";
        if (string.IsNullOrEmpty(codex)) return;
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default);
        using var box = new Sandbox("spino-codex-warm-e2e");
        var adapter = new Trex.Core.Agents.CodexAdapter(new Trex.Core.Runtime.ProcessRunner(box.Platform), box.Platform);
        var folder = Directory.CreateTempSubdirectory("spino-codex-warm-").FullName;
        var invocation = SpinoBrains.Invocation(folder, "system", "x", model, bridge.HttpSpec);
        var (overrides, environment) = adapter.AppServerSetup(codex, invocation);
        await using var warm = new SpinoCodexWarm(codex, overrides, environment, folder, new Trex.Core.Runtime.ProcessRunner(box.Platform));
        var thinker = new SpinoToolThinker("Codex", (_, _, _) => throw new InvalidOperationException("The kept Codex should have answered."), bridge)
        { Session = _ => Task.FromResult<ISpinoSession?>(warm) };
        foreach (var round in new[] { 1, 2, 3 })
        {
            lock (tools.Calls) tools.Calls.Clear();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var answer = await thinker.RunAsync("افتح الرسام", [], null, default);
            Assert.False(answer.Failed, answer.Error);
            Assert.False(warm.Unusable);
            Assert.Contains(tools.Calls, call => call.Tool == "open_app");
            Console.WriteLine($"warm codex round {round}: {clock.ElapsedMilliseconds} ms, reply={answer.Reply}");
        }
    }

    /// <summary>
    /// Spino's real tools (spino-tools, started the way the app starts it) behind a real OpenCode: the model's call reaches the real tool
    /// and its real answer goes back. Runs only where SPINO_E2E_PYTHON names the Python spino-tools is installed in, with the OpenCode ones.
    /// </summary>
    [Fact]
    public async Task Spinos_real_tools_answer_a_real_OpenCode()
    {
        var openCode = Environment.GetEnvironmentVariable("SPINO_E2E_OPENCODE");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL");
        var python = Environment.GetEnvironmentVariable("SPINO_E2E_PYTHON");
        if (string.IsNullOrEmpty(openCode) || string.IsNullOrEmpty(model) || string.IsNullOrEmpty(python)) return;
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        using var box = new Sandbox("spino-real-tools");
        await using var tools = new McpSpinoTools(box.Platform, new Trex.Core.Runtime.ProcessRunner(box.Platform), SpinoLocator.Spec(python, ""));
        SpinoBridge.ResetForTests();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        Assert.Contains("open_app", bridge.Tools);
        Assert.Contains("type_text", bridge.Tools);
        Assert.DoesNotContain("contact_delete", bridge.Tools);
        await using var openCodeHere = new SpinoOpenCode(openCode, Path.Combine(Path.GetTempPath(), "spino-e2e-" + Guid.NewGuid().ToString("N"))) { Tools = bridge.Spec };
        var thinker = new SpinoToolThinker("OpenCode", (system, text, ct) => openCodeHere.AskAsync(model, system, text, ct), bridge);
        var result = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.False(result.Failed, result.Error);
        var run = Assert.Single(result.Tools, run => run.Name == "open_app");
        // spino-tools answered (on a computer without Paint it says so), not the bridge saying the tools are missing.
        Assert.DoesNotContain("aren't running", run.Result.GetRawText());
        Console.WriteLine($"real tools: {run.Result.GetRawText()} reply={result.Reply} total={result.TotalMs}ms");
    }

    /// <summary>
    /// The way T-Rex itself runs OpenCode (its adapter), with Spino's request and tools: what Spino uses when its own OpenCode can't run
    /// a model. Runs only with SPINO_E2E_OPENCODE and SPINO_E2E_MODEL.
    /// </summary>
    [Fact]
    public async Task TRex_s_OpenCode_route_carries_Spinos_tools_too()
    {
        var openCode = Environment.GetEnvironmentVariable("SPINO_E2E_OPENCODE");
        var model = Environment.GetEnvironmentVariable("SPINO_E2E_MODEL");
        if (string.IsNullOrEmpty(openCode) || string.IsNullOrEmpty(model)) return;
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        using var box = new Sandbox("spino-trex-opencode");
        var adapter = new OpenCodeAdapter(new Trex.Core.Runtime.ProcessRunner(box.Platform), box.Platform);
        Assert.True(SpinoBrains.CarriesToolsItself(adapter));
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Status = AgentStatus.Supported, Path = openCode, Version = "1.19.6" };
        var folder = Directory.CreateTempSubdirectory("spino-trex-oc-").FullName;
        var thinker = new SpinoToolThinker("OpenCode", async (system, text, ct) =>
        {
            var spec = SpinoBrains.ForAdapter(adapter, bridge.Spec, folder, Directory.CreateTempSubdirectory("spino-tokens-").FullName);
            var invocation = SpinoBrains.Invocation(folder, system, text, model, spec);
            Assert.DoesNotContain("plan", OpenCodeAdapter.BuildArguments(invocation));
            var result = await adapter.RunAsync(detection, invocation, ct);
            Assert.True(result.Outcome == RunOutcome.Ok, result.Outcome + " " + result.Diagnostics);
            return result.Text;
        }, bridge);
        var answer = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.False(answer.Failed, answer.Error);
        Assert.Contains(tools.Calls, call => call.Tool == "open_app");
        Console.WriteLine($"trex route reply={answer.Reply} total={answer.TotalMs}ms");
    }

    private sealed class CannedThinker(string reply) : ISpinoThinker
    {
        public int Runs;
        public string Label => "fallback";
        public Action<string, JsonElement>? ToolStarting { get; set; }
        public Action<SpinoToolRun>? ToolFinished { get; set; }
        public Task<SpinoModelResult> RunAsync(string said, IReadOnlyList<SpinoChatLine> history, Action<string>? speak, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(new SpinoModelResult(reply, [], 1, 1, 1));
        }
        public Task<string?> SayAsync(string said, string done, IReadOnlyList<SpinoChatLine> history, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task An_agent_that_never_connected_to_Spinos_tools_hands_the_request_to_Spino_running_the_steps_itself()
    {
        SpinoBridge.ResetForTests();
        var bridge = await SpinoBridge.ForAsync(new RecordingTools(), default);
        var asked = 0;
        var spoken = new List<string>();
        var fallback = new CannedThinker("فتحت الرسام.");
        var thinker = new SpinoToolThinker("Agent", (_, _, _) => { asked++; return Task.FromResult("I can't, the computer control isn't connected."); }, bridge) { Fallback = fallback };
        var first = await thinker.RunAsync("افتح الرسام", [], spoken.Add, default);
        Assert.Equal("فتحت الرسام.", first.Reply);
        Assert.Contains("didn't get Spino's tools", first.Note);
        // The agent's words without tools are never said.
        Assert.DoesNotContain(spoken, line => line.Contains("isn't connected"));
        // From then on the request goes straight the working way.
        await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.Equal(1, asked);
        Assert.Equal(2, fallback.Runs);
    }

    [Fact]
    public void The_reply_s_tag_is_read_and_never_shown()
    {
        Assert.Equal(("فتحت الرسام.", "acted"), SpinoToolThinker.Marked("فتحت الرسام. [acted]"));
        Assert.Equal(("أهلاً!", "talk"), SpinoToolThinker.Marked("أهلاً! [Talk]"));
        Assert.Equal(("مش قادر.", "blocked"), SpinoToolThinker.Marked("مش قادر.\n[blocked]"));
        Assert.Equal(("ok", ""), SpinoToolThinker.Marked("ok"));
        Assert.Equal(("done here", ""), SpinoToolThinker.Marked("done [acted] here"));
    }

    [Fact]
    public async Task A_model_that_had_the_tools_but_did_nothing_for_an_action_is_asked_again_and_then_acts()
    {
        SpinoBridge.ResetForTests();
        var bridge = await SpinoBridge.ForAsync(new RecordingTools(), default);
        var asks = new List<string>();
        var fallback = new CannedThinker("fallback");
        var thinker = new SpinoToolThinker("Agent", (_, text, _) =>
        {
            asks.Add(text);
            if (asks.Count == 1) return Task.FromResult("I can't control the computer right now. [blocked]");
            // Second time it uses the tool (the bridge sees the call) and says so.
            bridge.ToolFinished?.Invoke(new SpinoToolRun("open_app", JsonSerializer.SerializeToElement(new { name = "paint" }),
                JsonSerializer.SerializeToElement(new { ok = true }), 1));
            return Task.FromResult("فتحت الرسام. [acted]");
        }, bridge) { Fallback = fallback, ToolsKept = () => true };
        var result = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.Equal("فتحت الرسام.", result.Reply);
        Assert.Single(result.Tools);
        Assert.Equal(2, asks.Count);
        Assert.Contains("connected and working", asks[1]);
        Assert.Equal(0, fallback.Runs);
    }

    [Fact]
    public async Task A_model_that_still_does_nothing_hands_the_action_to_Spino_and_a_chat_reply_is_left_alone()
    {
        SpinoBridge.ResetForTests();
        var bridge = await SpinoBridge.ForAsync(new RecordingTools(), default);
        var fallback = new CannedThinker("فتحت الرسام.");
        var thinker = new SpinoToolThinker("Agent", (_, text, _) => Task.FromResult(text.Contains("Person: أهلاً") ? "أهلاً بيك! [talk]" : "The tools aren't available. [blocked]"), bridge)
        { Fallback = fallback, ToolsKept = () => true };
        Assert.Equal("أهلاً بيك!", (await thinker.RunAsync("أهلاً", [], null, default)).Reply);
        Assert.Equal(0, fallback.Runs);
        var acted = await thinker.RunAsync("افتح الرسام", [], null, default);
        Assert.Equal("فتحت الرسام.", acted.Reply);
        Assert.Contains("didn't use its tools", acted.Note);
    }

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\Author Software\nvm\opencode.cmd", "\"C:\\Users\\me\\AppData\\Local\\Author Software\\nvm\\opencode.cmd\" --version")]
    [InlineData(@"C:\Program Files (x86)\tools & more\opencode.cmd", "\"C:\\Program Files (x86)\\tools & more\\opencode.cmd\" --version")]
    [InlineData(@"C:\Users\عبدالله\OneDrive\سطح المكتب\opencode.cmd", "\"C:\\Users\\عبدالله\\OneDrive\\سطح المكتب\\opencode.cmd\" --version")]
    [InlineData(@"C:\tools\opencode.cmd", @"C:\tools\opencode.cmd --version")]
    public void A_batch_file_anywhere_is_run_with_its_whole_path_quoted(string executable, string line)
    {
        Assert.Equal("/d /s /c \"" + line + "\"", SpinoOpenCode.CmdArguments(executable, ["--version"]));
    }

    /// <summary>
    /// An agent that starts Spino's tools without passing them their environment (as OpenCode 2 did) still reaches them: the relay takes
    /// the pipe and the token file from its arguments. Runs where SPINO_E2E_RELAY names a built T-Rex.
    /// </summary>
    [Fact]
    public async Task The_relay_works_without_its_environment()
    {
        var relay = Environment.GetEnvironmentVariable("SPINO_E2E_RELAY");
        if (string.IsNullOrEmpty(relay)) return;
        SpinoBridge.ResetForTests();
        var tools = new RecordingTools();
        var bridge = await SpinoBridge.ForAsync(tools, default, spec => spec with { Command = relay, Arguments = [Trex.Core.Connections.TrexControlBridge.RelayFlag] });
        Assert.Contains("--token-file", bridge.Spec.Arguments);
        Assert.DoesNotContain(bridge.Spec.SecretEnvironment[Trex.Core.Connections.TrexControlBridge.TokenVariable], bridge.Spec.Arguments);
        using var box = new Sandbox("spino-relay-args");
        var withoutEnvironment = bridge.Spec with { SecretEnvironment = new Dictionary<string, string>() };
        await using var session = await Trex.Core.Connections.McpSession.OpenAsync(box.Platform, new Trex.Core.Runtime.ProcessRunner(box.Platform), withoutEnvironment, default);
        Assert.Contains(session.Tools, tool => tool.Name == "open_app");
        await session.CallAsync("open_app", JsonSerializer.SerializeToElement(new { name = "paint" }), default);
        Assert.Contains(tools.Calls, call => call.Tool == "open_app");
    }
}
