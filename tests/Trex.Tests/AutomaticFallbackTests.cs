using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Inside the configured team a failed, unavailable or used-up agent hands its work on automatically, with no question.</summary>
public sealed class AutomaticFallbackTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };
    private static AgentRunResult Limited => new() { Outcome = RunOutcome.Failed, Reason = "HTTP 429 fixture", Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") };

    private static string PlanFor(string executor, string file = "") =>
        $$"""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Do it","objective":"Do the thing","executor":"{{executor}}","dependencies":[],"affected_files":[{{(file.Length > 0 ? $"\"{file}\"" : "")}}]}]}""";

    private static Func<AgentInvocation, AgentRunResult> Planner(string plan) => invocation =>
        invocation.Prompt.Contains("YOUR ASSIGNMENT:") ? Ok("""{"result":"done"}""") : Ok(invocation.Prompt.Contains("TASK RESULTS:\n[{") ? Done : plan);

    private static async Task<(Session Session, ScriptedHost Host, RequestEngine Engine)> RunAsync(Sandbox box, IReadOnlyList<TeamMember> members, TeamMember leader, string request = "Do the thing.",
        string backupLeader = "", string backupWorker = "", AgentLedger? ledger = null, IReadOnlyList<TeamMember>? spares = null, ApprovalDecision approval = ApprovalDecision.Allow,
        IReadOnlyDictionary<string, int>? consumption = null, RecoveryMode mode = RecoveryMode.Preapproved, int maxAutoFallbacks = 2)
    {
        var host = new ScriptedHost(approval);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = request, Leader = leader, Members = members, BackupAgent = backupLeader, BackupWorker = backupWorker,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            MaxAutoFallbacks = maxAutoFallbacks, Ledger = ledger, SpareMembers = spares ?? [], Consumption = consumption ?? new Dictionary<string, int>(),
            Recovery = new() { Mode = mode },
        }, new AgentRegistry(box.Platform, members.Concat(spares ?? []).Select(member => member.Adapter).ToList()), host, new SessionStore(box.Platform.Paths.Sessions));
        return (await engine.RunAsync(default), host, engine);
    }

    [Fact]
    public async Task A_leader_failure_hands_the_plan_to_the_backup_leader_with_no_prompt_and_logs_both_agents()
    {
        using var box = new Sandbox("fallback-leader");
        var leader = FixtureAdapter.Member(box.Platform, "leader", true, run: _ => Limited);
        var backup = FixtureAdapter.Member(box.Platform, "backup", true, run: Planner(PlanFor("Auto")));
        var other = FixtureAdapter.Member(box.Platform, "other", true, run: Planner(PlanFor("Auto")));
        var (session, host, engine) = await RunAsync(box, [leader, backup, other], leader, backupLeader: "backup");
        Assert.Equal(0, host.ApprovalRequests);
        Assert.DoesNotContain(host.ApprovalTitles, title => title.Contains("another agent", StringComparison.OrdinalIgnoreCase));
        Assert.True(engine.BackupActivated);
        var handoff = Assert.Single(session.Timeline, entry => entry.Text.StartsWith("Handoff leader to backup"));
        Assert.Contains("Reason:", handoff.Text);
        Assert.Equal("backup", session.Leader.ToLowerInvariant());
    }

    /// <summary>
    /// Regression: the team's only agent (OpenCode) ran out of its free quota while planning and the request failed, although Codex was
    /// set up. Planning and replies now get the same one-time offer a plan step gets: enable one more agent for this request.
    /// </summary>
    [Fact]
    public async Task A_lone_leader_out_of_quota_while_planning_is_offered_a_spare_agent()
    {
        using var box = new Sandbox("fallback-spare-planning");
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: _ => Limited);
        var spare = FixtureAdapter.Member(box.Platform, "spare", true, capabilities: [Capability.Planning, Capability.ReadFiles, Capability.WriteFiles],
            run: Planner(PlanFor("Auto")));
        var (session, host, _) = await RunAsync(box, [lead], lead, spares: [spare]);
        Assert.Contains("Enable one more agent?", host.ApprovalTitles);
        Assert.NotEmpty(((FixtureAdapter)spare.Adapter).Invocations);
        Assert.True(session.Status != SessionStatus.Failed, string.Join("\n", session.Timeline.Select(entry => entry.Kind + ": " + entry.Text)));
    }

    [Fact]
    public async Task A_failed_worker_goes_to_the_backup_worker_before_other_members_with_no_prompt()
    {
        using var box = new Sandbox("fallback-worker");
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner(PlanFor("worker")));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:") ? Limited : Ok(Done));
        var member = FixtureAdapter.Member(box.Platform, "member", true, run: _ => Ok("""{"result":"member did it"}"""));
        var reserve = FixtureAdapter.Member(box.Platform, "reserve", true, run: _ => Ok("""{"result":"reserve did it"}"""));
        var (session, host, engine) = await RunAsync(box, [lead, worker, member, reserve], lead, backupWorker: "reserve");
        Assert.Equal(0, host.ApprovalRequests);
        Assert.Equal("reserve", Assert.Single(session.Tasks).Agent);
        Assert.True(engine.BackupWorkerActivated);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Handoff worker to reserve") && entry.Text.Contains("Reason:"));
    }

    /// <summary>
    /// Work order item 100: turning automatic failover off only gated the in-call failover; a task reassigned before it started moved
    /// with no prompt. With failover off, the reassignment now asks, and a refusal leaves the task stopped.
    /// </summary>
    [Theory]
    [InlineData(ApprovalDecision.Deny)]
    [InlineData(ApprovalDecision.Allow)]
    public async Task With_automatic_failover_off_a_task_that_must_move_asks_first(ApprovalDecision answer)
    {
        using var box = new Sandbox("fallback-failover-off-" + answer);
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner(PlanFor("tired")));
        var tired = FixtureAdapter.Member(box.Platform, "tired", true, run: _ => Ok("""{"result":"should not run"}"""));
        var fresh = FixtureAdapter.Member(box.Platform, "fresh", true, run: _ => Ok("""{"result":"done by fresh"}"""));
        var ledger = new AgentLedger();
        ledger.SetQuota("tired", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota, Windows = [new("5-hour", 60, null)] });
        var (session, host, _) = await RunAsync(box, [lead, tired, fresh], lead, ledger: ledger, consumption: new Dictionary<string, int> { ["tired"] = 50 },
            approval: answer, maxAutoFallbacks: 0);
        Assert.Contains("Switch to another agent?", host.ApprovalTitles);
        Assert.Equal(0, ((FixtureAdapter)tired.Adapter).Calls);
        var task = Assert.Single(session.Tasks);
        if (answer == ApprovalDecision.Deny)
        {
            Assert.Equal("tired", task.Agent);
            Assert.NotEqual(TaskState.Done, task.State);
        }
        else Assert.Contains(task.Agent, new[] { "lead", "fresh" });
    }

    [Fact]
    public async Task An_agent_that_used_up_its_consumption_hands_its_task_on_without_a_prompt()
    {
        using var box = new Sandbox("fallback-consumption");
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner(PlanFor("tired")));
        var tired = FixtureAdapter.Member(box.Platform, "tired", true, run: _ => Ok("""{"result":"should not run"}"""));
        var fresh = FixtureAdapter.Member(box.Platform, "fresh", true, run: _ => Ok("""{"result":"done by fresh"}"""));
        var ledger = new AgentLedger();
        ledger.SetQuota("tired", new AccountUsage { Reported = true, Origin = UsageOrigin.ProviderQuota, Windows = [new("5-hour", 60, null)] });
        var (session, host, _) = await RunAsync(box, [lead, tired, fresh], lead, ledger: ledger, consumption: new Dictionary<string, int> { ["tired"] = 50 });
        Assert.Equal(0, host.ApprovalRequests);
        Assert.Contains(Assert.Single(session.Tasks).Agent, new[] { "lead", "fresh" });
        Assert.Equal(0, ((FixtureAdapter)tired.Adapter).Calls);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Handoff tired to") && entry.Text.Contains("used up the consumption"));
    }

    [Fact]
    public async Task When_nobody_on_the_team_can_take_the_work_the_only_question_is_the_smallest_fix()
    {
        using var box = new Sandbox("fallback-spare");
        // The task changes a file; the planner and the named worker may not edit files, so nobody on the team can take it.
        var lead = FixtureAdapter.Member(box.Platform, "lead", false, run: Planner(PlanFor("reader", "a.txt")));
        var reader = FixtureAdapter.Member(box.Platform, "reader", false, run: _ => Ok("""{"result":"cannot write"}"""));
        var spare = FixtureAdapter.Member(box.Platform, "spare", true, run: _ => Ok("""{"result":"written by spare"}"""));
        var (session, host, _) = await RunAsync(box, [lead, reader], lead, spares: [spare]);
        var question = Assert.Single(host.ApprovalList);
        Assert.Equal("Enable one more agent?", question.Title);
        Assert.Contains("spare", question.Detail);
        Assert.Equal("spare", Assert.Single(session.Tasks).Agent);
    }

    [Fact]
    public async Task Denying_the_proposed_agent_leaves_the_task_blocked_and_nothing_is_switched()
    {
        using var box = new Sandbox("fallback-spare-denied");
        var lead = FixtureAdapter.Member(box.Platform, "lead", false, run: Planner(PlanFor("reader", "a.txt")));
        var reader = FixtureAdapter.Member(box.Platform, "reader", false, run: _ => Ok("""{"result":"cannot write"}"""));
        var spare = FixtureAdapter.Member(box.Platform, "spare", true, run: _ => Ok("""{"result":"written by spare"}"""));
        var (session, host, _) = await RunAsync(box, [lead, reader], lead, spares: [spare], approval: ApprovalDecision.Deny);
        Assert.Single(host.ApprovalList);
        Assert.Equal("reader", Assert.Single(session.Tasks).Agent);
        Assert.Equal(0, ((FixtureAdapter)spare.Adapter).Calls);
    }

    [Fact]
    public void The_chain_orders_the_backup_leader_first_for_a_leader_and_the_backup_workers_first_for_a_worker()
    {
        Assert.True(FallbackChain.Key(true, true, int.MaxValue) < FallbackChain.Key(true, false, int.MaxValue));
        Assert.True(FallbackChain.Key(false, false, 0) < FallbackChain.Key(false, false, 1));
        Assert.True(FallbackChain.Key(false, false, 1) < FallbackChain.Key(false, true, int.MaxValue));
        Assert.True(FallbackChain.Key(false, true, int.MaxValue) < FallbackChain.Key(false, false, int.MaxValue));
        Assert.Equal("Leader, then Backup Leader, then Backup Worker, then Member", FallbackChain.Order);
    }

    [Fact]
    public void The_use_another_agent_question_no_longer_exists_in_the_engine()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var events = File.ReadAllText(Path.Combine(directory.FullName, "src", "Trex.Core", "Orchestration", "RequestEngine.Events.cs"));
        Assert.DoesNotContain("Use another agent?", events);
    }

    [Fact]
    public void Per_agent_differences_are_adapter_data_and_the_engine_has_no_agent_id_branch()
    {
        var ollama = new OllamaAdapter();
        Assert.Equal((2.2, 256), (ollama.CharsPerToken, ollama.PromptOverheadTokens));
        using var box = new Sandbox("adapter-data");
        Assert.Equal((3.0, 128), (new FixtureAdapter(box.Platform, "x").CharsPerToken, new FixtureAdapter(box.Platform, "x").PromptOverheadTokens));
        Assert.True(new AntigravityAdapter(new ProcessRunner(box.Platform), box.Platform).RetriesOnceAfterEarlyStop);
        Assert.False(new CodexAdapter(new ProcessRunner(box.Platform), box.Platform).RetriesOnceAfterEarlyStop);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        foreach (var file in new[] { "RequestEngine.cs", "RequestEngine.Collaboration.cs", "RequestEngine.Memory.cs" })
        {
            var text = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Trex.Core", "Orchestration", file));
            Assert.DoesNotContain("Id == \"ollama\"", text);
            Assert.DoesNotContain("Id == \"antigravity\"", text);
        }
    }
}
