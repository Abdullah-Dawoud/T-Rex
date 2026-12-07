using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Bugs found by real-agent runs; each test pins the fix.</summary>
public class RegressionTests
{
    [Theory]
    [InlineData("Not logged in", Trex.Core.Agents.AuthState.SignedOut)]
    [InlineData("Access is denied.", Trex.Core.Agents.AuthState.Unknown)]
    [InlineData("unexpected argument 'status'", Trex.Core.Agents.AuthState.Unknown)]
    public void Codex_auth_probe_distinguishes_sign_out_from_cli_failure(string stderr, Trex.Core.Agents.AuthState expected)
    {
        var result = new Trex.Core.Runtime.ProcessResult { Outcome = Trex.Core.Runtime.ProcessOutcome.ExitNonZero, Stderr = stderr };
        Assert.Equal(expected, Trex.Core.Agents.CodexAdapter.InterpretLoginStatus(result).State);
    }

    [Theory]
    [InlineData("some-cloud:cloud", "local-model:latest", false)]
    [InlineData("qwen2.5:7b", "deepseek-coder:6.7b", false)]
    [InlineData("vendor/model", "vendor/model:latest", true)]
    // Work order item 129: a namespaced request from the default library matches the short name Ollama reports.
    [InlineData("library/qwen2.5:7b", "qwen2.5:7b", true)]
    [InlineData("registry.ollama.ai/library/qwen2.5", "qwen2.5:latest", true)]
    [InlineData("vendor/qwen2.5:7b", "qwen2.5:7b", false)]
    public void Ollama_model_identity_accepts_default_tag_but_rejects_substitution(string requested, string reported, bool matches)
    {
        Assert.Equal(matches, Trex.Core.Agents.OllamaAdapter.SameModelTag(requested, reported));
    }

    [Theory]
    [InlineData("```json\n{\"goal_status\":\"COMPLETE\",\"reason\":\"ok\",\"verification\":\"v\",\"tasks\":[]}\n```\nDone.")]
    [InlineData("Here is the plan:\n{\"goal_status\":\"COMPLETE\",\"reason\":\"a } in text\",\"verification\":\"v\",\"tasks\":[]} ```")]
    public void Leader_json_followed_by_text_is_accepted(string reply)
    {
        var plan = LeaderPlanParser.Parse(reply, [], _ => "codex");
        Assert.Equal(GoalStatus.Complete, plan.Status);
    }

    [Fact]
    public async Task Gemini_without_credentials_is_reported_as_sign_in_required()
    {
        // Real Gemini CLI 0.9 prints its startup error as a JSON document on stderr; T-Rex showed only '"error": {'.
        using var sandbox = new Sandbox("gemini-auth");
        sandbox.Mode("gemini", "auth-json");
        var core = sandbox.Core();
        core.Settings.Leader = "gemini-cli";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Hello", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["gemini-cli"]), profile, [], []);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(SessionStatus.StartFailed, session.Status);
        Assert.Contains("needs you to sign in", session.Outcome!.Reason);
        Assert.DoesNotContain("\"error\": {", session.Outcome.Reason);
    }

    [Fact]
    public void A_second_process_does_not_interrupt_a_session_that_is_still_running()
    {
        using var sandbox = new Sandbox("owner");
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var live = new Session { Request = "live", Status = SessionStatus.Running, OwnerPid = self.Id, OwnerStarted = new DateTimeOffset(self.StartTime) };
        var dead = new Session { Request = "dead", Status = SessionStatus.Running, OwnerPid = self.Id, OwnerStarted = DateTimeOffset.UtcNow.AddDays(-3) };
        store.Save(live);
        store.Save(dead);
        Assert.Equal([dead.Id], store.MarkInterrupted());
        Assert.Equal(SessionStatus.Running, store.Load(live.Id)!.Status);
    }

    /// <summary>Minimal Ollama API: /api/version, /api/tags and a streaming /api/chat.</summary>
    private sealed class FakeOllama : IDisposable
    {
        private readonly LoopbackHttpServer _server;
        public string LastPrompt { get; private set; } = "";
        public int Port => _server.Port;

        public FakeOllama(string answer)
        {
            _server = new LoopbackHttpServer((path, request) =>
            {
                string body;
                if (path == "/api/version") body = "{\"version\":\"9.9.9\"}";
                else if (path == "/api/tags") body = "{\"models\":[{\"name\":\"tiny:1b\"},{\"name\":\"big:cloud\"}]}";
                else
                {
                    LastPrompt = request;
                    body = "{\"message\":{\"role\":\"assistant\",\"content\":\"<think>hidden</think>\"},\"done\":false}\n" +
                           "{\"message\":{\"role\":\"assistant\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(answer) + "},\"done\":false}\n" +
                           "{\"done\":true,\"prompt_eval_count\":12,\"eval_count\":3}\n";
                }
                return body;
            });
        }

        public void Dispose() => _server.Dispose();
    }

    [Fact]
    public async Task Text_only_team_gets_a_direct_answer_and_hidden_thinking_is_removed()
    {
        using var sandbox = new Sandbox("ollama");
        using var ollama = new FakeOllama("391 مرحبا");
        Environment.SetEnvironmentVariable("OLLAMA_HOST", $"127.0.0.1:{ollama.Port}");
        Environment.SetEnvironmentVariable("TREX_OLLAMA_PATH", Sandbox.FakeAgentPath);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["ollama"]);
        Assert.Equal(Trex.Core.Agents.PrivacyKind.Mixed, Assert.Single(members).Privacy);
        var engine = core.CreateRequest(sandbox.Project, "What is 17 x 23?", new ScriptedHost(), members, profile, [], []);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal("391 مرحبا", session.Outcome!.Reason);
        Assert.DoesNotContain(session.Messages, message => message.Text.Contains("hidden"));
        Assert.Contains("What is 17 x 23?", ollama.LastPrompt);
        Assert.Equal(12, session.Usage["ollama"].InputTokens);
        Assert.Null(session.Usage["ollama"].CostUsd);
    }
}
