using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Hierarchical failover: the Backup Leader works as a normal worker and is promoted only when the Leader fails;
/// the Backup Worker is held in reserve, replaces failed workers and never leads. Work shares never activate a backup.
/// </summary>
public class BackupLeaderPolicyTests
{
    private const string ThreeTasks = """
        {"goal_status":"CONTINUE","reason":"Three files.","tasks":[
          {"id":"a","title":"Write A","objective":"Create a.txt","executor":"Auto","dependencies":[],"affected_files":["a.txt"]},
          {"id":"b","title":"Write B","objective":"Create b.txt","executor":"Auto","dependencies":[],"affected_files":["b.txt"]},
          {"id":"c","title":"Write C","objective":"Create c.txt","executor":"Auto","dependencies":[],"affected_files":["c.txt"]}]}
        """;
    private const string AntigravityTask = """
        {"goal_status":"CONTINUE","reason":"One file.","tasks":[
          {"id":"a","title":"Write A","objective":"Create a.txt","executor":"Antigravity","dependencies":[],"affected_files":["a.txt"]}]}
        """;
    private const string OpenCodeTask = """
        {"goal_status":"CONTINUE","reason":"One file.","tasks":[
          {"id":"a","title":"Write A","objective":"Create a.txt","executor":"OpenCode","dependencies":[],"affected_files":["a.txt"]},
          {"id":"b","title":"Check A","objective":"Read a.txt and confirm it exists","executor":"Antigravity","dependencies":["a"],"affected_files":[]}]}
        """;
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""";

    private static async Task<(Session Session, RequestEngine Engine)> Run(Sandbox sandbox, string request, Action<TrexCore> configure, string[] agents)
    {
        var core = sandbox.Core();
        core.Settings.Approvals.AskBeforeWrites = false;
        configure(core);
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: agents);
        var engine = core.CreateRequest(sandbox.Project, request, new ScriptedHost(), members, profile, [], []);
        return (await engine.RunAsync(CancellationToken.None), engine);
    }

    private static void Roles(TrexCore core, string leader, string backupLeader = "", string backupWorker = "")
    {
        core.Settings.Leader = leader;
        core.Settings.BackupAgent = backupLeader;
        core.Settings.BackupWorker = backupWorker;
    }

    private static string Trace(Session session) => string.Join("\n", session.Timeline.Select(entry => entry.Text)
        .Concat(session.Runs.Select(run => $"RUN {run.AgentId} {run.Outcome} {run.Reason}"))
        .Concat(session.Tasks.Select(task => $"TASK {task.Id} {task.Agent} {task.State} {task.Error}")));

    [Fact]
    public async Task A_backup_worker_with_high_confidence_receives_no_work_while_everyone_is_healthy()
    {
        using var sandbox = new Sandbox("backup-worker-share");
        sandbox.LeaderPlans(ThreeTasks, Done);
        var (session, engine) = await Run(sandbox, "Create three files", core =>
        {
            Roles(core, "codex", backupWorker: "claude-code");
            core.Settings.Routing = RoutingPreset.Balanced;
            core.Settings.AgentOptions["claude-code"].Confidence = 100;
        }, ["codex", "antigravity", "claude-code"]);
        Assert.Equal(3, session.Tasks.Count);
        Assert.DoesNotContain(session.Tasks, task => task.Agent == "claude-code");
        Assert.DoesNotContain(session.Runs, run => run.AgentId == "claude-code");
        Assert.False(engine.BackupWorkerActivated);
        Assert.False(engine.BackupActivated);
    }

    [Fact]
    public async Task The_backup_leader_works_as_a_normal_worker_while_the_leader_is_healthy()
    {
        using var sandbox = new Sandbox("backup-leader-works");
        sandbox.LeaderPlans(AntigravityTask, Done);
        var (session, engine) = await Run(sandbox, "Create a.txt", core => Roles(core, "codex", backupLeader: "antigravity", backupWorker: "opencode"),
            ["codex", "antigravity", "opencode"]);
        Assert.Equal("Codex", session.Leader);
        Assert.Equal("antigravity", Assert.Single(session.Tasks).Agent);
        Assert.Contains(session.Runs, run => run.AgentId == "antigravity" && run.Outcome == "Ok");
        Assert.False(engine.BackupActivated);
        Assert.False(engine.BackupWorkerActivated);
        Assert.DoesNotContain(session.Runs, run => run.AgentId == "opencode");
    }

    [Fact]
    public async Task Leader_failure_promotes_the_backup_leader_and_the_backup_worker_takes_its_worker_share()
    {
        using var sandbox = new Sandbox("backup-promotion");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(AntigravityTask, Done);
        var (session, engine) = await Run(sandbox, "Create a.txt", core => Roles(core, "codex", backupLeader: "antigravity", backupWorker: "opencode"),
            ["codex", "antigravity", "opencode"]);
        Assert.True(engine.BackupActivated, Trace(session));
        Assert.Equal("Antigravity", session.Leader);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Backup Leader Antigravity took over after Codex failed"));
        var task = Assert.Single(session.Tasks);
        Assert.Equal("opencode", task.Agent);
        Assert.True(engine.BackupWorkerActivated);
        Assert.Contains(session.Runs, run => run.AgentId == "opencode" && run.Outcome == "Ok");
        Assert.Equal(TaskState.Done, task.State);
    }

    [Fact]
    public async Task A_failed_worker_is_replaced_by_the_backup_worker_without_promoting_anyone()
    {
        using var sandbox = new Sandbox("backup-worker-replaces");
        sandbox.Mode("agy", "fail-start");
        sandbox.LeaderPlans(AntigravityTask, Done);
        var (session, engine) = await Run(sandbox, "Create a.txt", core => Roles(core, "codex", backupLeader: "claude-code", backupWorker: "opencode"),
            ["codex", "antigravity", "claude-code", "opencode"]);
        Assert.Equal("Codex", session.Leader);
        Assert.False(engine.BackupActivated, Trace(session));
        Assert.True(engine.BackupWorkerActivated, Trace(session));
        Assert.Contains(session.Runs, run => run.AgentId == "opencode" && run.Outcome == "Ok");
        Assert.DoesNotContain(session.Runs, run => run.AgentId == "claude-code");
    }

    [Fact]
    public async Task The_backup_worker_never_becomes_leader()
    {
        using var sandbox = new Sandbox("backup-worker-not-leader");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(Done);
        var (session, engine) = await Run(sandbox, "Hello", core => Roles(core, "codex", backupWorker: "claude-code"),
            ["codex", "antigravity", "claude-code"]);
        Assert.NotEqual("Claude Code", session.Leader);
        Assert.Equal("Antigravity", session.Leader);
        Assert.False(engine.BackupActivated);
    }

    [Fact]
    public async Task A_failed_model_retries_on_the_same_agents_backup_model_before_another_agent_takes_over()
    {
        using var sandbox = new Sandbox("backup-model");
        sandbox.Mode("opencode", "quota");
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var (session, _) = await Run(sandbox, "Create a.txt", core =>
        {
            Roles(core, "codex");
            core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main", BackupModel = "fixture/backup" };
        }, ["codex", "antigravity", "opencode"]);
        var text = Trace(session);
        // The backup model is tried first (the fake provider refuses every model), and only then does another agent take over.
        Assert.Contains(session.Timeline, entry => entry.Text.StartsWith("Switched to backup model:", StringComparison.Ordinal) && entry.Text.Contains("fixture/backup"));
        var backup = session.Timeline.ToList().FindIndex(entry => entry.Text.StartsWith("Switched to backup model:", StringComparison.Ordinal) && entry.Text.Contains("fixture/backup"));
        var handover = session.Timeline.ToList().FindIndex(entry => entry.Text.Contains("Authorized continuation"));
        Assert.True(backup >= 0 && (handover < 0 || backup < handover), text);
    }

    [Fact]
    public async Task Quota_exhaustion_moves_the_unfinished_task_and_does_not_retry_the_exhausted_provider()
    {
        using var sandbox = new Sandbox("quota-fallback");
        sandbox.Mode("opencode", "quota");
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var (session, _) = await Run(sandbox, "Create a.txt", core => Roles(core, "codex"), ["codex", "antigravity", "opencode"]);
        Assert.True(session.Runs.Count(run => run.AgentId == "opencode") == 1, Trace(session)); // refused once, never retried
        var write = session.Tasks[0];
        Assert.True(write.State == TaskState.Done, Trace(session));
        Assert.NotEqual("opencode", write.Agent);
        Assert.Equal(TaskState.Done, session.Tasks[1].State);
        Assert.NotEqual(SessionStatus.Failed, session.Status);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
        Assert.Contains(session.RecoveryCheckpoints, checkpoint => checkpoint.Availability == nameof(AgentAvailabilityState.UsageExhausted));
    }

    [Fact]
    public async Task Quota_exhaustion_after_finished_commands_still_fails_over_to_the_backup_worker()
    {
        using var sandbox = new Sandbox("quota-after-work");
        sandbox.Mode("opencode", "quota-after-work");
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var (session, _) = await Run(sandbox, "Create a.txt", core => Roles(core, "codex"), ["codex", "antigravity", "opencode"]);
        Assert.Equal(1, session.Runs.Count(run => run.AgentId == "opencode"));
        Assert.NotEqual("opencode", session.Tasks[0].Agent);
        Assert.Equal(TaskState.Done, session.Tasks[0].State);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
        Assert.NotEqual(SessionStatus.Failed, session.Status);
    }

    [Theory]
    [InlineData("Free usage limit reached. Free models work in OpenCode; subscribe to OpenCode Go to keep going", AgentAvailabilityState.UsageExhausted)]
    [InlineData("Rate limit exceeded for this key", AgentAvailabilityState.RateLimited)]
    [InlineData("HTTP 429 Too Many Requests", AgentAvailabilityState.RateLimited)]
    [InlineData("Quota exceeded for metric", AgentAvailabilityState.UsageExhausted)]
    public void Provider_exhaustion_phrases_are_recoverable_states(string text, AgentAvailabilityState expected) =>
        Assert.Equal(expected, ProviderConnectionStatus.FromTransportError(text)!.State);

    [Fact]
    public async Task A_disabled_backup_leader_is_not_promoted()
    {
        using var sandbox = new Sandbox("backup-disabled");
        sandbox.Mode("codex", "fail-start");
        sandbox.LeaderPlans(Done);
        var (session, engine) = await Run(sandbox, "Hello", core =>
        {
            Roles(core, "codex", backupLeader: "claude-code");
            core.Settings.BackupEnabled = false;
        }, ["codex", "antigravity", "claude-code"]);
        Assert.False(engine.BackupActivated);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("Backup Leader"));
    }

    [Fact]
    public async Task Automatic_leader_choice_skips_both_backup_roles()
    {
        using var sandbox = new Sandbox("backup-auto-leader");
        sandbox.LeaderPlans(Done);
        var (session, _) = await Run(sandbox, "Hello", core =>
        {
            Roles(core, "auto", backupLeader: "claude-code", backupWorker: "antigravity");
            core.Settings.QualityOrder = ["claude-code", "antigravity", "codex"];
        }, ["codex", "antigravity", "claude-code"]);
        Assert.Equal("Codex", session.Leader);
    }

    [Fact]
    public void Each_agent_holds_one_role_and_each_role_one_agent()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetLeader(settings, "codex");
        Assert.False(OrchestrationRoles.SetBackupLeader(settings, "codex"));
        Assert.False(OrchestrationRoles.SetBackupWorker(settings, "codex"));
        Assert.True(OrchestrationRoles.SetBackupLeader(settings, "antigravity"));
        Assert.True(OrchestrationRoles.SetBackupWorker(settings, "opencode"));
        Assert.Equal(AgentRole.Leader, OrchestrationRoles.RoleOf(settings, "codex"));
        Assert.Equal(AgentRole.BackupLeader, OrchestrationRoles.RoleOf(settings, "antigravity"));
        Assert.Equal(AgentRole.BackupWorker, OrchestrationRoles.RoleOf(settings, "opencode"));

        // Moving the Backup Worker to Backup Leader replaces the previous Backup Leader, which becomes a normal worker.
        OrchestrationRoles.SetRole(settings, "opencode", AgentRole.BackupLeader);
        Assert.Equal("opencode", settings.BackupAgent);
        Assert.Equal("", settings.BackupWorker);
        Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(settings, "antigravity"));

        // Promoting a backup to Leader clears its backup role.
        OrchestrationRoles.SetLeader(settings, "opencode");
        Assert.Equal("", settings.BackupAgent);
        Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(settings, "codex"));
        OrchestrationRoles.ClearLeader(settings);
        Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(settings, "auto"));
    }

    [Fact]
    public void Contradictory_saved_roles_are_repaired_and_disabled_roles_are_not_effective()
    {
        var settings = new TrexSettings { Leader = "codex", BackupAgent = "CODEX", BackupWorker = "codex" };
        Assert.True(OrchestrationRoles.Normalize(settings));
        Assert.Equal("", settings.BackupAgent);
        Assert.Equal("", settings.BackupWorker);
        settings.BackupAgent = "claude-code"; settings.BackupWorker = "claude-code";
        Assert.True(OrchestrationRoles.Normalize(settings));
        Assert.Equal("claude-code", settings.BackupAgent);
        Assert.Equal("", settings.BackupWorker);
        settings.BackupWorker = "opencode";
        Assert.Equal("claude-code", OrchestrationRoles.EffectiveBackupLeader(settings));
        Assert.Equal("opencode", OrchestrationRoles.EffectiveBackupWorker(settings));
        settings.BackupEnabled = false; settings.BackupWorkerEnabled = false;
        Assert.Equal("", OrchestrationRoles.EffectiveBackupLeader(settings));
        Assert.Equal("", OrchestrationRoles.EffectiveBackupWorker(settings));
    }

    [Theory]
    [InlineData("provider.quota", 429, AgentAvailabilityState.UsageExhausted)]
    [InlineData("provider.rate-limit", 429, AgentAvailabilityState.RateLimited)]
    [InlineData("provider.auth", 401, AgentAvailabilityState.AuthenticationRequired)]
    [InlineData("provider.unknown", 503, AgentAvailabilityState.TemporarilyUnavailable)]
    [InlineData("provider.unknown", 429, AgentAvailabilityState.RateLimited)]
    [InlineData("provider.no-route", null, AgentAvailabilityState.AdapterConfigurationError)]
    public void OpenCode_structured_errors_are_classified(string type, int? status, AgentAvailabilityState expected) =>
        Assert.Equal(expected, OpenCodeAdapter.StructuredFailure(type, status)!.State);

    [Theory]
    [InlineData("Error: You've hit your usage limit. Upgrade to Pro", AgentAvailabilityState.UsageExhausted)]
    [InlineData("Claude AI usage limit reached|1795400000", AgentAvailabilityState.UsageExhausted)]
    [InlineData("429 RESOURCE_EXHAUSTED: quota exceeded", AgentAvailabilityState.UsageExhausted)]
    [InlineData("stream error: rate limit exceeded, retry later", AgentAvailabilityState.RateLimited)]
    public void Cli_quota_diagnostics_are_classified(string stderr, AgentAvailabilityState expected) =>
        Assert.Equal(expected, ProviderConnectionStatus.FromTransportError(stderr)!.State);

    [Fact]
    public void Slow_cancelled_and_network_failures_are_not_quota_failures()
    {
        Assert.Equal(AgentAvailabilityState.NotResponding, ProviderConnectionStatus.FromTransportError("connect ETIMEDOUT 1.2.3.4:443")!.State);
        Assert.Equal(AgentAvailabilityState.Disconnected, ProviderConnectionStatus.FromTransportError("getaddrinfo ENOTFOUND api")!.State);
        Assert.Null(ProviderConnectionStatus.FromTransportError("the model said quota is a nice word"[..0]));
        Assert.False(RequestEngine.ProviderRefusedBeforeWork(new AgentRunResult { Outcome = RunOutcome.Cancelled }));
        Assert.False(RequestEngine.ProviderRefusedBeforeWork(new AgentRunResult { Outcome = RunOutcome.TimedOut }));
        Assert.True(RequestEngine.ProviderRefusedBeforeWork(new AgentRunResult { Outcome = RunOutcome.Failed, Failure = new(AgentAvailabilityState.UsageExhausted) }));
        Assert.False(RequestEngine.ProviderRefusedBeforeWork(new AgentRunResult { Outcome = RunOutcome.Failed, Failure = new(AgentAvailabilityState.UsageExhausted), SideEffectsPossible = true }));
    }
}
