using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexProviderEventsTests
{
    [Theory]
    [InlineData("getaddrinfo EAI_AGAIN host", "dns_failure")]
    [InlineData("network is unreachable", "network_unreachable")]
    [InlineData("proxy connection closed", "endpoint_unreachable")]
    [InlineData("connection timed out", "connection_timeout")]
    [InlineData("response ended prematurely", "stream_interrupted")]
    public void Transport_errors_have_separate_evidence_codes(string evidence, string expected)
    {
        var failure = ProviderConnectionStatus.FromTransportError(evidence);
        Assert.NotNull(failure);
        Assert.Equal(expected, failure.Code);
        Assert.True(ProviderConnectionStatus.RequiresExplicitContinuation(failure));
    }

    [Fact]
    public void A_successful_provider_with_nonzero_exit_does_not_show_connection_failure()
    {
        Assert.Equal("", ProviderConnectionStatus.Describe(new() { Outcome = "Ok", ProcessOutcome = "ExitNonZero" }));
    }

    [Fact]
    public void Antigravity_reports_explicit_native_MCP_denial_as_a_blocked_tool()
    {
        using var payload = JsonDocument.Parse("""
            {"step_type":"tool","step_index":3,"tool_name":"call_mcp_tool","state":"FAILED",
             "tool_info":{"error":{"message":"Permission check failed for MCP tool trex_workspace/list_entries."}}}
            """);
        var activities = new List<AgentActivity>();
        UsageReport? usage = null;
        AntigravityAdapter.HandleStep(payload.RootElement, new()
        {
            Prompt = "", WorkingDirectory = Path.GetTempPath(), OnActivity = activities.Add,
        }, ref usage, []);

        var activity = Assert.Single(activities);
        Assert.Equal(RuntimeEventKind.McpCall, activity.EventKind);
        Assert.Equal("Blocked", activity.State);
        Assert.True(activity.ExecutionPrevented);
        Assert.Contains("trex_workspace/list_entries", activity.Detail);
    }

    [Theory]
    [InlineData("shutdown-after-read", false)]
    [InlineData("shutdown-after-command", true)]
    public async Task OpenCode_private_process_keeps_shutdown_and_command_evidence_separate(string mode, bool inspect)
    {
        using var box = new Sandbox("opencode-shutdown");
        box.Mode("opencode", mode);
        var core = box.Core();
        core.Settings.Leader = "opencode";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Inspect the fixture", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["opencode"]), profile, [], [], mode: Trex.Core.Orchestration.ChatMode.Plan).RunAsync(default);
        var run = session.Runs[0];
        Assert.DoesNotContain("--standalone", run.CommandLine); // a private server would hide the user's configured providers
        Assert.Equal("ExitNonZero", run.ProcessOutcome);
        Assert.Equal("session.interrupted", run.ProviderFailureCode);
        Assert.Equal(1, run.ExitCode);
        Assert.Null(run.HostTermination);
        // A dropped connection before any side effect is waited out and the same call is made again, bounded by
        // RequestOptions.TransportRecoveryAttempts (3 by default). One that may already have run a command is not repeated.
        Assert.All(session.Runs, item => Assert.Equal("session.interrupted", item.ProviderFailureCode));
        Assert.Equal(inspect ? 1 : 1 + 3, session.Runs.Count);
        Assert.Equal(inspect, session.RecoveryCheckpoints[0].WriteInspectionRequired);
        Assert.Equal(inspect, session.Events.Any(item => item.Kind == RuntimeEventKind.CommandCompleted && item.ExitCode == 0));
    }

    [Fact]
    public void Codex_spawn_completion_does_not_claim_child_completion()
    {
        var events = Codex("item.completed", """{"id":"spawn-1","type":"collab_tool_call","tool":"spawn_agent","sender_thread_id":"main","receiver_thread_ids":["child"],"agents_states":{"child":{"status":"running","message":"private child transcript"}},"status":"completed"}""");
        var activity = Assert.Single(events);
        Assert.Equal(RuntimeEventKind.SubAgentStarted, activity.EventKind);
        Assert.Equal("child", activity.ChildAgent);
        Assert.Equal("main", activity.ParentId);
        Assert.DoesNotContain("private", activity.Text + activity.Detail);
    }

    [Fact]
    public void Codex_wait_reports_only_explicit_child_completion_and_failures()
    {
        var events = Codex("item.completed", """{"id":"wait-1","type":"collab_tool_call","tool":"wait","sender_thread_id":"main","receiver_thread_ids":["done","active","failed"],"agents_states":{"done":{"status":"completed","message":"private result"},"active":{"status":"running"},"failed":{"status":"errored","message":"private error"}},"status":"completed"}""");
        Assert.Equal(RuntimeEventKind.SubAgentCompleted, Assert.Single(events, e => e.ChildAgent == "done").EventKind);
        Assert.Equal(RuntimeEventKind.Status, Assert.Single(events, e => e.ChildAgent == "active").EventKind);
        Assert.Equal(RuntimeEventKind.Error, Assert.Single(events, e => e.ChildAgent == "failed").EventKind);
        Assert.All(events, e => Assert.DoesNotContain("private", e.Text + e.Detail));
    }

    [Fact]
    public void Codex_file_and_command_events_keep_paths_and_full_safe_command()
    {
        var file = Assert.Single(Codex("item.completed", """{"id":"edit-1","type":"file_change","changes":[{"kind":"update","path":"src/Widget.cs"}]}"""));
        Assert.Equal(RuntimeEventKind.FileChanged, file.EventKind);
        Assert.Equal("src/Widget.cs", file.Path);
        var command = Assert.Single(Codex("item.started", """{"id":"command-1","type":"command_execution","command":"dotnet test tests/Trex.Tests/Trex.Tests.csproj --no-restore"}"""));
        Assert.Equal("dotnet test tests/Trex.Tests/Trex.Tests.csproj --no-restore", command.Detail);
        Assert.Equal("command_execution", command.NativeType);
        Assert.Equal(RuntimeEventSource.Provider, command.Source);
    }

    [Theory]
    [InlineData("codex", "120", "20")]
    [InlineData("claude", "40", null)]
    public async Task Provider_usage_retains_numeric_metadata_without_inventing_missing_counts(string provider, string input, string? cached)
    {
        using var box = new Sandbox("provider-usage");
        var runner = new Trex.Core.Runtime.ProcessRunner(box.Platform);
        IAgentAdapter adapter = provider == "codex" ? new CodexAdapter(runner, box.Platform) : new ClaudeCodeAdapter(runner, box.Platform);
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath },
            new() { Prompt = "T-Rex direct reply. Hello", WorkingDirectory = box.Project }, default);
        Assert.True(result.Success, result.Reason);
        Assert.NotNull(result.Usage);
        Assert.Equal(input, result.Usage.RawMetadata["input_tokens"]);
        Assert.Equal(cached, result.Usage.CachedInputTokens?.ToString());
        Assert.Null(result.Usage.ReasoningTokens);
        Assert.All(result.Usage.RawMetadata.Values, value => Assert.True(value == "null" || decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)));
    }
    [Fact]
    public void Claude_reports_subagent_lifecycle_and_usage_without_child_transcript()
    {
        var events = new List<AgentActivity>();
        var tasks = new Dictionary<string, string>();
        Claude("""{"type":"system","subtype":"task_started","task_id":"child-1","description":"Review changed files","task_type":"local_agent","tool_use_id":"agent-call"}""", events, tasks);
        Claude("""{"type":"system","subtype":"task_progress","task_id":"child-1","description":"Checking tests","last_tool_name":"Read","usage":{"total_tokens":120,"tool_uses":2,"duration_ms":800}}""", events, tasks);
        Claude("""{"type":"assistant","parent_tool_use_id":"agent-call","message":{"content":[{"type":"text","text":"private transcript"},{"type":"thinking","thinking":"private reasoning"},{"type":"tool_use","id":"read-1","name":"Read","input":{"file_path":"src/Widget.cs"}}]}}""", events, tasks);
        Claude("""{"type":"system","subtype":"task_notification","task_id":"child-1","status":"completed","summary":"private child summary"}""", events, tasks);
        Assert.Equal(RuntimeEventKind.SubAgentStarted, events[0].EventKind);
        Assert.Equal("child-1", events[0].ChildAgent);
        Assert.Equal("agent-call", events[0].ParentId);
        Assert.Equal("120", events[1].Usage!.RawMetadata["total_tokens"]);
        Assert.Null(events[1].Usage!.InputTokens);
        Assert.Equal(RuntimeEventKind.FileRead, events[2].EventKind);
        Assert.Equal("child-1", events[2].ChildAgent);
        Assert.Equal("src/Widget.cs", events[2].Path);
        Assert.Equal(RuntimeEventKind.SubAgentCompleted, events[3].EventKind);
        Assert.All(events, e => Assert.DoesNotContain("private", e.Text + e.Detail));
    }

    [Fact]
    public void Claude_background_bash_is_not_presented_as_subagent()
    {
        var events = new List<AgentActivity>();
        var tasks = new Dictionary<string, string>();
        Claude("""{"type":"system","subtype":"task_started","task_id":"bash-1","task_type":"local_bash","description":"Run tests"}""", events, tasks);
        Claude("""{"type":"system","subtype":"task_notification","task_id":"bash-1","status":"completed"}""", events, tasks);
        Assert.Empty(events);
    }

    [Fact]
    public void A_powershell_command_is_a_terminal_command_with_its_purpose()
    {
        var events = new List<AgentActivity>();
        var tasks = new Dictionary<string, string>();
        Claude("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"ps-1","name":"PowerShell","input":{"command":"pip install x","description":"Install x"}}]}}""", events, tasks);
        Claude("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"ps-1","content":"done"}]}}""", events, tasks);
        Assert.All(events, item => Assert.Equal(AgentSurface.Terminal, item.Surface));
        Assert.Equal("Install x", events[0].Purpose);
        Assert.Contains(events, item => item.Kind == ActivityKind.Output && item.Text == "done");
    }

    [Fact]
    public void Claude_failed_child_is_error_and_bash_result_keeps_unknown_exit_code()
    {
        var events = new List<AgentActivity>();
        var tasks = new Dictionary<string, string>();
        Claude("""{"type":"system","subtype":"task_started","task_id":"child-2","task_type":"remote_agent","tool_use_id":"agent-2"}""", events, tasks);
        Claude("""{"type":"system","subtype":"task_notification","task_id":"child-2","status":"failed","summary":"private transcript"}""", events, tasks);
        Assert.Equal(RuntimeEventKind.Error, events[1].EventKind);
        Claude("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"bash-1","name":"Bash","input":{"command":"dotnet test"}}]}}""", events, tasks);
        Claude("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"bash-1","content":"2 passed"}]}}""", events, tasks);
        Assert.Contains(events, e => e.Kind == ActivityKind.Output && e.Text == "2 passed");
        Assert.Null(events[^1].ExitCode);
        Assert.Equal(RuntimeEventSource.Provider, events[^1].Source);
        Assert.DoesNotContain(events, e => e.Detail.Contains("private"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Claude_file_change_requires_successful_tool_result(bool failed)
    {
        var events = new List<AgentActivity>();
        var tasks = new Dictionary<string, string>();
        Claude("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"edit-1","name":"Edit","input":{"file_path":"src/Widget.cs"}}]}}""", events, tasks);
        Assert.DoesNotContain(events, e => e.EventKind == RuntimeEventKind.FileChanged);
        Claude("{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"edit-1\",\"is_error\":" + (failed ? "true" : "false") + ",\"content\":\"Tool result\"}]}}", events, tasks);
        Assert.Equal(failed ? RuntimeEventKind.Error : RuntimeEventKind.FileChanged, events[^1].EventKind);
        Assert.Equal("src/Widget.cs", events[^1].Path);
    }
    private static void Claude(string json, List<AgentActivity> events, Dictionary<string, string> tasks)
    {
        using var document = JsonDocument.Parse(json);
        ClaudeCodeAdapter.HandleOperationalEvent(document.RootElement, new() { Prompt = "", WorkingDirectory = ".", OnActivity = events.Add }, tasks);
    }
    private static List<AgentActivity> Codex(string type, string json)
    {
        var events = new List<AgentActivity>();
        using var document = JsonDocument.Parse(json);
        CodexAdapter.HandleItem(type, document.RootElement, new() { Prompt = "", WorkingDirectory = ".", OnActivity = events.Add }, [], new());
        return events;
    }
}



