using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Agents;

namespace Trex.Tests;

public class EngineTests
{
    private static async Task<Session> Run(Sandbox sandbox, string request, IEngineHost? host = null, string leader = "codex", string[]? agents = null, Action<TrexCore>? configure = null, CancellationToken cancellationToken = default, Action<RequestEngine>? onEngine = null)
    {
        var core = sandbox.Core();
        core.Settings.Leader = leader;
        core.Settings.Approvals.AskBeforeWrites = host is not null;
        configure?.Invoke(core);
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: agents ?? ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, request, host ?? new ScriptedHost(), members, profile, [], []);
        onEngine?.Invoke(engine);
        return await engine.RunAsync(cancellationToken);
    }

    private const string TwoTasks = """
        {"goal_status":"CONTINUE","reason":"Two files.","tasks":[
          {"id":"a","title":"Write A","objective":"Create a.txt","executor":"Antigravity","dependencies":[],"affected_files":["a.txt"]},
          {"id":"b","title":"Write B","objective":"Create docs/b.txt","executor":"Codex","dependencies":[],"affected_files":["docs/b.txt"]}]}
        """;
    private const string Done = """{"goal_status":"COMPLETE","reason":"Both files exist.","verification":"a.txt and docs/b.txt checked.","tasks":[]}""";

    [Fact]
    public async Task Question_is_answered_directly_without_tasks()
    {
        using var sandbox = new Sandbox("direct");
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"The answer is 42.","verification":"Read README.","tasks":[]}""");
        var session = await Run(sandbox, "What is the answer?");
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Empty(session.Tasks);
        Assert.Contains(session.Messages, message => message.Type == MessageType.Result && message.Text.Contains("42"));
        Assert.Contains(session.Timeline, entry => entry.Text == "Request received");
    }

    [Fact]
    public async Task Parallel_tasks_write_files_and_are_verified()
    {
        using var sandbox = new Sandbox("parallel");
        sandbox.LeaderPlans(TwoTasks, Done);
        var session = await Run(sandbox, "Create two files");
        Assert.True(session.Status == SessionStatus.Complete, string.Join("\n", session.Timeline.Select(entry => entry.Text).Concat(session.Runs.Select(run => $"{run.Agent} {run.Outcome} {run.Reason}"))));
        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
        Assert.True(File.Exists(Path.Combine(sandbox.Project, "a.txt")));
        Assert.Contains("مرحبا ✓ café", File.ReadAllText(Path.Combine(sandbox.Project, "docs", "b.txt")));
        Assert.Contains(session.Changes, change => change.Path == "docs/b.txt" && change.Kind == "added");
        Assert.Contains(session.Messages, message => message.Type == MessageType.Assignment && message.To == "Antigravity");
        Assert.Contains(session.Messages, message => message.Type == MessageType.ToolEvent);
        // Hidden reasoning emitted by the agent must never reach the Agent Room.
        Assert.DoesNotContain(session.Messages, message => message.Text.Contains("SECRET REASONING"));
        Assert.Contains(session.Usage, pair => pair.Key == "codex" && pair.Value.InputTokens == 360);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("→ Antigravity"));
        Assert.Equal(session.Id, new SessionStore(sandbox.Platform.Paths.Sessions).List().Single().Id);
    }

    [Fact]
    public async Task Leader_falls_back_when_first_agent_cannot_start()
    {
        using var sandbox = new Sandbox("fallback");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(Done);
        var session = await Run(sandbox, "Hello");
        Assert.Equal(SessionStatus.CompleteWithFallback, session.Status);
        Assert.Equal("Antigravity", session.Leader);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Fallback);
        Assert.Contains(session.Outcome!.WhatHappened, line => line.Contains("recovered"));
    }

    [Fact]
    public async Task Failed_leader_hands_over_to_the_configured_backup_agent()
    {
        using var sandbox = new Sandbox("backup-leader");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(Done);
        var session = await Run(sandbox, "Hello", agents: ["codex", "antigravity", "claude-code"], configure: core => core.Settings.BackupAgent = "claude-code");
        Assert.Equal(SessionStatus.CompleteWithFallback, session.Status);
        Assert.Equal("Claude Code", session.Leader);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Fallback);
    }

    [Fact]
    public async Task Failed_leader_without_a_backup_still_recovers_through_another_agent()
    {
        using var sandbox = new Sandbox("no-backup-leader");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(Done);
        var session = await Run(sandbox, "Hello", agents: ["codex", "antigravity", "claude-code"]);
        Assert.Equal(SessionStatus.CompleteWithFallback, session.Status);
        Assert.NotEqual("Codex", session.Leader);
    }

    [Fact]
    public async Task Antigravity_recovers_after_a_process_crash_without_switching_agents()
    {
        using var sandbox = new Sandbox("agy-recovery");
        sandbox.Mode("agy", "fail-once");
        Environment.SetEnvironmentVariable("FAKE_AGY_FAIL_ONCE_MARKER", Path.Combine(sandbox.Root, "failed-once"));
        var setup = sandbox.Core();
        var profile = setup.SettingsStore.LoadProject(sandbox.Project);
        profile.Team = "saved-team";
        profile.AgentOptions["antigravity"] = new AgentOptions { Model = "auto" };
        profile.SkillOverrides["saved-skill"] = true;
        setup.SettingsStore.SaveProject(profile);
        setup.Skills.AddMcpServer("Saved connection", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>(), "saved-connection");
        var session = await Run(sandbox, "Hello", leader: "antigravity", agents: ["antigravity"]);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal(["Failed", "Ok"], session.Runs.Where(run => run.AgentId == "antigravity").Select(run => run.Outcome));
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("retrying once"));
        Assert.Equal("Antigravity", session.Leader);
        var restarted = sandbox.Core();
        var restored = restarted.SettingsStore.LoadProject(sandbox.Project);
        Assert.Equal("saved-team", restored.Team);
        Assert.Equal("auto", restored.AgentOptions["antigravity"].Model);
        Assert.True(restored.SkillOverrides["saved-skill"]);
        Assert.Contains(restarted.Skills.Installed(), skill => skill.Id == "saved-connection");
        Assert.NotNull(restarted.Sessions.Load(session.Id));
    }

    [Fact]
    public async Task Antigravity_starts_a_clean_process_after_one_is_killed()
    {
        using var sandbox = new Sandbox("agy-killed-process");
        var core = sandbox.Core();
        var adapter = core.Registry.Get("antigravity")!;
        var detection = core.Registry.DetectionForRun("antigravity");
        var first = await adapter.RunAsync(detection, new AgentInvocation
        {
            Prompt = "T-Rex direct reply. Hello", WorkingDirectory = sandbox.Project, Timeout = TimeSpan.FromSeconds(20),
            OnProcessStarted = pid => System.Diagnostics.Process.GetProcessById(pid).Kill(),
        }, CancellationToken.None);
        Assert.False(first.Success);
        var second = await adapter.RunAsync(core.Registry.DetectionForRun("antigravity"), new AgentInvocation
        {
            Prompt = "T-Rex direct reply. Hello", WorkingDirectory = sandbox.Project, Timeout = TimeSpan.FromSeconds(20),
        }, CancellationToken.None);
        Assert.True(second.Success, second.Reason);
    }

    [Fact]
    public async Task Antigravity_error_result_with_text_is_not_a_successful_answer()
    {
        using var sandbox = new Sandbox("agy-error-result");
        sandbox.Mode("agy", "error-result");
        var core = sandbox.Core();
        var adapter = core.Registry.Get("antigravity")!;
        var result = await adapter.RunAsync(core.Registry.DetectionForRun("antigravity"), new AgentInvocation
        {
            Prompt = "T-Rex direct reply. Hello", WorkingDirectory = sandbox.Project, Timeout = TimeSpan.FromSeconds(20),
        }, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("ERROR", result.Reason);
    }

    [Fact]
    public async Task Request_start_fails_when_no_agent_can_plan()
    {
        using var sandbox = new Sandbox("startfail");
        sandbox.Mode("codex", "fail-start");
        sandbox.Mode("agy", "fail-start");
        var session = await Run(sandbox, "Hello");
        Assert.Equal(SessionStatus.StartFailed, session.Status);
        Assert.Contains("No agent could plan", session.Outcome!.Reason);
    }

    [Fact]
    public async Task A_task_whose_declared_file_exists_is_done_even_when_the_agent_reports_no_result()
    {
        using var sandbox = new Sandbox("delivered-despite-exit");
        sandbox.Mode("codex", "no-result");
        sandbox.LeaderPlans(TwoTasks, Done);
        var session = await Run(sandbox, "Create two files", leader: "antigravity", configure: core => core.Settings.AutoFailover = false);
        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
        Assert.True(File.Exists(Path.Combine(sandbox.Project, "docs", "b.txt")));
    }

    [Fact]
    public async Task One_failed_task_gives_partial()
    {
        using var sandbox = new Sandbox("partial");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(TwoTasks.Replace("\"Codex\"", "\"Codex\""), """{"goal_status":"BLOCKED","reason":"Codex failed.","tasks":[]}""");
        // Automatic failover off: the failed task stays failed and the request is partial.
        var session = await Run(sandbox, "Create two files", leader: "antigravity", configure: core => core.Settings.AutoFailover = false);
        Assert.Equal(SessionStatus.Partial, session.Status);
        Assert.Equal(1, session.Outcome!.Done);
    }

    [Fact]
    public async Task One_failed_task_moves_to_the_other_agent_when_failover_is_on()
    {
        using var sandbox = new Sandbox("partial-failover");
        sandbox.Mode("codex", "no-result");
        sandbox.LeaderPlans(TwoTasks, """{"goal_status":"COMPLETE","reason":"Both files exist.","verification":"Checked both files.","tasks":[]}""");
        var session = await Run(sandbox, "Create two files", leader: "antigravity");
        Assert.Equal(2, session.Outcome!.Done);
        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
    }

    [Fact]
    public async Task Leader_question_is_answered_by_the_user_and_the_session_continues()
    {
        using var sandbox = new Sandbox("input");
        sandbox.LeaderPlans("""{"goal_status":"NEEDS_INPUT","reason":"Need a choice.","question":"Which database should I use?","tasks":[]}""", Done.Replace("Both files exist.", "Using PostgreSQL."));
        var host = new ScriptedHost(ApprovalDecision.Allow, "PostgreSQL");
        var session = await Run(sandbox, "Set up the database", host);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal("Which database should I use?", Assert.Single(host.Questions));
        Assert.Contains(session.Messages, message => message.Type == MessageType.Answer && message.From == "User" && message.Text == "PostgreSQL");
        Assert.Contains("PostgreSQL", Assert.Single(session.Answers));
    }

    [Theory]
    [InlineData("BLOCKED")]
    [InlineData("COMPLETE")]
    public async Task Denied_file_changes_skip_writing_tasks_and_cannot_complete_the_request(string reviewStatus)
    {
        using var sandbox = new Sandbox("deny");
        sandbox.LeaderPlans(TwoTasks, $$"""{"goal_status":"{{reviewStatus}}","reason":"Writes were not allowed.","tasks":[]}""");
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var session = await Run(sandbox, "Create two files", host);
        Assert.Equal(1, host.ApprovalRequests);
        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Skipped, task.State));
        // A refusal is the person's decision, not a failure: fd35f211 ends the run Cancelled ("Stopped by you"), and DeniedWriteTests pins that.
        Assert.Equal(SessionStatus.Cancelled, session.Status);
        // The record carries WHY: the person pressed Deny, they did not press Stop, so every screen can say "You declined" without guessing.
        Assert.True(session.EndedByDenial);
        Assert.Equal(RunOutcomeWords.Declined, SessionStatusText.Label(session.Status, declined: session.EndedByDenial));
        Assert.Equal("Declined", session.Events.Last(item => item.Kind == RuntimeEventKind.TaskCompleted).State);
        Assert.DoesNotContain(session.Messages, item => item.Type == MessageType.Result);
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "a.txt")));
    }

    [Fact]
    public async Task Cancel_stops_agents_and_marks_the_session_cancelled()
    {
        using var sandbox = new Sandbox("cancel");
        sandbox.Mode("codex", "slow");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var started = DateTime.UtcNow;
        var session = await Run(sandbox, "Take forever", cancellationToken: cancellation.Token);
        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30));
        await Task.Delay(500);
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("Trex.FakeAgent"));
    }

    [Fact]
    public async Task Agent_questions_are_delivered_to_the_other_agent()
    {
        using var sandbox = new Sandbox("mail");
        sandbox.Mode("agy", "ask-agent");
        sandbox.LeaderPlans("""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Check","objective":"Check config","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""", Done);
        var session = await Run(sandbox, "Check the config");
        Assert.Contains(session.Messages, message => message.Type == MessageType.Question && message.From == "Antigravity" && message.To == "Codex");
        Assert.Contains(session.Messages, message => message.Type == MessageType.Answer && message.From == "Codex" && message.Text.Contains("PostgreSQL"));
    }

    [Fact]
    public async Task Dependencies_run_in_order()
    {
        using var sandbox = new Sandbox("deps");
        sandbox.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Chain.","tasks":[
              {"id":"first","title":"First","objective":"Create one.txt","executor":"Codex","dependencies":[],"affected_files":["one.txt"]},
              {"id":"second","title":"Second","objective":"Create two.txt","executor":"Antigravity","dependencies":["First"],"affected_files":["two.txt"]}]}
            """, Done);
        var session = await Run(sandbox, "Chain");
        var first = session.Tasks.Single(task => task.Title == "First");
        var second = session.Tasks.Single(task => task.Title == "Second");
        Assert.Equal([first.Id], second.Dependencies);
        Assert.True(second.Started >= first.Ended);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("antigravity")]
    [InlineData("claude-code")]
    [InlineData("gemini-cli")]
    [InlineData("opencode")]
    public async Task Unicode_survives_every_agent_protocol(string leader)
    {
        using var sandbox = new Sandbox("utf8-" + leader);
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"{{ECHO}}","verification":"echo","tasks":[]}""");
        const string request = "اكتب مرحبا — emoji 🎉, accents café, CJK 你好, quote \" and backslash \\";
        var session = await Run(sandbox, request, leader: leader, agents: [leader]);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Contains(session.Messages, message => message.Type == MessageType.Result && message.Text.StartsWith(request, StringComparison.Ordinal));
        // Every prompt entry must be BOM-free. 6177c39c made the fake agent also log the OpenCode permission config it was handed
        // ("opencode-permission|{...}"), which is not a prompt and carries no BOM marker, so that line is not an entry to check.
        var entries = sandbox.FakeLog().Where(line => !line.StartsWith("opencode-permission|", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(entries);
        Assert.All(entries, line => Assert.EndsWith("nobom", line));
    }
}
