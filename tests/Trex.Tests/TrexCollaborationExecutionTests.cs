using System.Text;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Teams;
using Xunit.Abstractions;

namespace Trex.Tests;

public sealed class TrexCollaborationExecutionTests
{
    private readonly ITestOutputHelper _output;

    public TrexCollaborationExecutionTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Simple_isolated_build_uses_one_agent()
    {
        var decision = CollaborationExecution.Decide(
            new(RequestKind.Build, NeededCapability.EditProject, "One bounded text edit"),
            [], maxParallel: 3, isolatedText: true);

        Assert.Equal(CollaborationStrategy.SingleAgent, decision.Strategy);
        Assert.Contains("isolated", decision.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Independent_tasks_use_parallel_when_capacity_exists()
    {
        var tasks = new[] { PlanTask("a"), PlanTask("b") };

        var decision = CollaborationExecution.Decide(Intent(), tasks, maxParallel: 2);

        Assert.Equal(CollaborationStrategy.Parallel, decision.Strategy);
    }

    [Fact]
    public void Dependencies_choose_sequential_execution()
    {
        var tasks = new[] { PlanTask("a"), PlanTask("b", dependencies: ["a"]) };

        var decision = CollaborationExecution.Decide(Intent(), tasks, maxParallel: 3);

        Assert.Equal(CollaborationStrategy.Sequential, decision.Strategy);
    }

    [Fact]
    public void Explicit_dependent_review_chooses_generator_reviewer()
    {
        var tasks = new[]
        {
            PlanTask("generate", title: "Generate draft"),
            PlanTask("review", title: "Review generated draft", dependencies: ["generate"]),
        };

        var decision = CollaborationExecution.Decide(Intent(), tasks, maxParallel: 3);

        Assert.Equal(CollaborationStrategy.GeneratorReviewer, decision.Strategy);
        Assert.Contains("review", decision.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Preview_task_is_not_misclassified_as_reviewer()
    {
        var tasks = new[]
        {
            PlanTask("design", title: "Prepare design"),
            PlanTask("preview", title: "Preview design"),
        };

        var decision = CollaborationExecution.Decide(Intent(), tasks, maxParallel: 2);

        Assert.Equal(CollaborationStrategy.Parallel, decision.Strategy);
    }

    [Fact]
    public void Reviewer_retains_strategy_after_producer_completes()
    {
        var producer = PlanTask("produce");
        producer.State = TaskState.Done;
        Assert.Equal(CollaborationStrategy.GeneratorReviewer,
            CollaborationExecution.Decide(Intent(), [producer, PlanTask("review", title: "Review output", dependencies: ["produce"])], 3).Strategy);
    }

    [Fact]
    public void Larger_task_graph_uses_orchestrator_workers()
    {
        var tasks = new[] { PlanTask("a"), PlanTask("b"), PlanTask("c") };

        var decision = CollaborationExecution.Decide(Intent(), tasks, maxParallel: 3);

        Assert.Equal(CollaborationStrategy.OrchestratorWorkers, decision.Strategy);
    }

    [Fact]
    public void Tokens_read_from_the_cache_do_not_use_up_a_runs_budget()
    {
        // Codex: the cache is inside the input. Claude Code: beside it.
        Assert.Equal(1_196_115 - 1_106_560 + 16_641, RequestEngine.NewTokens(new() { InputTokens = 1_196_115, CachedInputTokens = 1_106_560, OutputTokens = 16_641 }));
        Assert.Equal(700, RequestEngine.NewTokens(new() { InputTokens = 500, CachedInputTokens = 90_000, OutputTokens = 200 }));
        Assert.Equal(0, RequestEngine.NewTokens(new()));
    }

    [Fact]
    public void Default_budget_keeps_count_limits_and_has_no_wall_clock_deadlines()
    {
        var budget = new CollaborationBudget();
        var contract = new DelegatedTaskContract();

        Assert.Equal(48, budget.MaximumInvocations);
        Assert.Equal(Timeout.InfiniteTimeSpan, budget.MaximumElapsed);
        Assert.Equal(Timeout.InfiniteTimeSpan, budget.MaximumPlanning);
        // Ceilings, not targets: FitsContext (RequestEngine.Collaboration) already refuses a prompt larger than the chosen model accepts.
        // They are high enough for multi-stage 3D work (many tool events per scene) and still finite so a runaway loop stops.
        Assert.Equal(500_000, budget.MaximumPromptCharacters);
        Assert.Equal(5_000_000, budget.MaximumTotalPromptCharacters);
        Assert.True(budget.MaximumTotalPromptCharacters > budget.MaximumPromptCharacters);
        Assert.Equal(5_000_000, budget.MaximumObservedTokens);
        Assert.Equal(2048, budget.MaximumToolEvents);
        Assert.Equal(128, budget.MaximumTasks);
        Assert.Empty(contract.InputTaskIds);
        Assert.Empty(contract.AcceptanceCriteria);
        Assert.Empty(contract.OutputArtifacts);
        Assert.Equal(0, contract.Attempt);
    }

    [Fact]
    public async Task Dispatch_budget_zero_blocks_before_agent_invocation()
    {
        var prepared = 0;
        var (sandbox, session) = await RunQuestionBudgetAsync("budget-zero", new() { MaximumInvocations = 0 }, () => prepared++);
        using (sandbox)
        {
            Assert.Equal(0, prepared);
            Assert.Empty(session.Dispatches);
            Assert.Empty(session.RecoveryCheckpoints);
            Assert.Empty(sandbox.FakeLog());
            Assert.Contains("invocation budget", session.BudgetExceededReason, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Dispatch_budget_one_records_one_completed_invocation()
    {
        var (sandbox, session) = await RunQuestionBudgetAsync("budget-one", new() { MaximumInvocations = 1 });
        using (sandbox)
        {
            Assert.Single(sandbox.FakeLog());
            Assert.Equal("Terminal", Assert.Single(session.Dispatches).State);
        }
    }

    [Fact]
    public async Task Invocation_budget_one_prevents_second_planned_dispatch()
    {
        using var sandbox = new Sandbox("budget-one-build");
        var core = sandbox.Core();
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"edit","title":"Edit README","objective":"Edit README.md.","executor":"Codex","dependencies":[],"affected_files":["README.md"]}]}""");
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["codex"]));
        var options = EngineOptions(sandbox, core, member, Intent(), new() { MaximumInvocations = 1 });
        options = CopyWithDepartment(options, JobTeamCatalog.Get("software-builder")!, new(ExecutionShape.Planned, [], [], false));
        var session = await new RequestEngine(options, core.Registry, new ScriptedHost(), new SessionStore(core.Platform.Paths.Sessions)).RunAsync(CancellationToken.None);

        Assert.Single(session.Dispatches);
        Assert.Single(sandbox.FakeLog());
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
        Assert.DoesNotContain(session.Tasks, task => task.State == TaskState.Done);
        Assert.Contains("invocation budget", session.BudgetExceededReason, StringComparison.OrdinalIgnoreCase);

        using var cumulativeSandbox = new Sandbox("budget-total-build");
        var cumulativeCore = cumulativeSandbox.Core();
        var cumulativeMember = Assert.Single(cumulativeCore.BuildMembers(cumulativeCore.SettingsStore.LoadProject(cumulativeSandbox.Project), agentIds: ["codex"]));
        cumulativeSandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"edit","title":"Edit README","objective":"Edit README.md.","executor":"Codex","dependencies":[],"affected_files":["README.md"]}]}""");
        var cumulativeOptions = EngineOptions(cumulativeSandbox, cumulativeCore, cumulativeMember, Intent(), new() { MaximumTotalPromptCharacters = session.ReservedPromptCharacters + 100 });
        cumulativeOptions = CopyWithDepartment(cumulativeOptions, JobTeamCatalog.Get("software-builder")!, new(ExecutionShape.Planned, [], [], false));
        var cumulative = await new RequestEngine(cumulativeOptions, cumulativeCore.Registry, new ScriptedHost(), new SessionStore(cumulativeCore.Platform.Paths.Sessions)).RunAsync(CancellationToken.None);
        Assert.Single(cumulative.Dispatches);
        Assert.Contains("Cumulative request prompt budget", cumulative.BudgetExceededReason);
    }

    [Fact]
    public async Task A_budget_blocked_task_dispatch_is_not_an_attempt_and_leaves_no_dispatch_record()
    {
        using var sandbox = new Sandbox("budget-blocked-task");
        var core = sandbox.Core();
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"edit","title":"Edit README","objective":"Edit README.md.","executor":"Codex","dependencies":[],"affected_files":["README.md"]}]}""");
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["codex"]));
        var options = EngineOptions(sandbox, core, member, Intent(), new() { MaximumInvocations = 1 });
        options = CopyWithDepartment(options, JobTeamCatalog.Get("software-builder")!, new(ExecutionShape.Planned, [], [], false));
        var session = await new RequestEngine(options, core.Registry, new ScriptedHost(), new SessionStore(core.Platform.Paths.Sessions)).RunAsync(CancellationToken.None);

        // Planning took the only invocation slot. The task's dispatch was refused before any provider ran, so it is not an attempt: the task
        // is not reported as one that started, no run was recorded, and the attempt counter did not move, which is what the replay guard keys on.
        var task = Assert.Single(session.Tasks);
        Assert.Equal(0, task.Attempts);
        Assert.DoesNotContain(session.Dispatches, dispatch => dispatch.TaskId == task.Id);
        Assert.DoesNotContain(session.Runs, run => run.TaskId == task.Id);
        // Nothing about the task ran, so it is reported as blocked and not as one that started and failed.
        Assert.Equal(TaskState.Blocked, task.State);
        Assert.Contains("invocation budget", task.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("invocation budget", session.BudgetExceededReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Prompt_and_elapsed_budgets_block_before_agent_invocation()
    {
        var (promptSandbox, promptSession) = await RunQuestionBudgetAsync("budget-prompt", new() { MaximumPromptCharacters = 1 });
        using (promptSandbox)
        {
            Assert.Empty(promptSession.Dispatches);
            Assert.Empty(promptSandbox.FakeLog());
            Assert.Contains("context budget", promptSession.BudgetExceededReason, StringComparison.OrdinalIgnoreCase);
        }

        var (timeSandbox, timeSession) = await RunQuestionBudgetAsync("budget-time", new() { MaximumElapsed = TimeSpan.Zero });
        using (timeSandbox)
        {
            Assert.Empty(timeSession.Dispatches);
            Assert.Empty(timeSandbox.FakeLog());
            Assert.Contains("elapsed-time budget", timeSession.BudgetExceededReason, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Task_budget_blocks_an_oversized_plan_before_execution()
    {
        using var sandbox = new Sandbox("budget-tasks");
        var core = sandbox.Core();
        // The repair reply is over budget too (item 52 gives the leader one repair), so nothing may run.
        const string oversized = """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"edit","title":"Edit README","objective":"Edit README.md.","executor":"Codex","dependencies":[],"affected_files":["README.md"]}]}""";
        sandbox.LeaderPlans(oversized, oversized);
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["codex"]));
        var options = EngineOptions(sandbox, core, member, Intent(), new() { MaximumTasks = 0 });
        options = CopyWithDepartment(options, JobTeamCatalog.Get("software-builder")!, new(ExecutionShape.Planned, [], [], false));
        var session = await new RequestEngine(options, core.Registry, new ScriptedHost(), new SessionStore(core.Platform.Paths.Sessions)).RunAsync(CancellationToken.None);

        Assert.Empty(session.Tasks);
        // Item 52: an over-budget plan is an invalid plan, so the leader gets one repair call; nothing runs when it is still over budget.
        Assert.Equal(2, session.Dispatches.Count);
        Assert.Equal(2, sandbox.FakeLog().Count());
        Assert.NotEqual(SessionStatus.Complete, session.Status);
        Assert.Contains("task budget", session.Outcome!.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Offline_ABC_fixture_measures_calls_and_artifact_checks_without_quality_claims()
    {
        // A is a capable single fake agent. B retains the current planned department route.
        // C executes the same request through the integrated isolated-text engine route. This is
        // an offline fixture comparison, not an old-binary replay or a provider-quality benchmark.
        var a = await RunSingleAgentFixture("abc-a");
        var b = await RunEngineFixture("abc-b", plannedDepartment: true);
        var c = await RunEngineFixture("abc-c", plannedDepartment: false, decide: true);

        Assert.Equal(1, a.Invocations);
        Assert.Equal(3, b.Invocations);
        Assert.Equal(1, c.Invocations);
        Assert.True(a.ArtifactVerified);
        Assert.True(b.ArtifactVerified);
        Assert.True(c.ArtifactVerified);
        Assert.Equal(a.ArtifactSha256, c.ArtifactSha256);
        _output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            evaluation = "offline fake-adapter fixtures; no provider quality, cost, or historical-binary claim",
            A_single_agent = new { a.Invocations, a.Elapsed, a.ArtifactVerified, a.ArtifactSha256 },
            B_current_planned_route = new { b.Invocations, b.Elapsed, b.ArtifactVerified, b.ArtifactSha256 },
            C_improved_isolated_route = new { c.Invocations, c.Elapsed, c.ArtifactVerified, c.ArtifactSha256 },
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private static RequestIntent Intent() => new(RequestKind.Build, NeededCapability.EditProject, "Fixture graph");

    private static TaskItem PlanTask(string id, string title = "", IReadOnlyList<string>? dependencies = null) => new()
    {
        Id = id,
        Title = title,
        Objective = title,
        Agent = "codex",
        Dependencies = dependencies?.ToList() ?? [],
    };

    private static async Task<(int Invocations, bool ArtifactVerified, string ArtifactSha256, TimeSpan Elapsed)> RunSingleAgentFixture(string name)
    {
        using var sandbox = new Sandbox(name);
        var core = sandbox.Core();
        var adapter = core.Registry.Get("codex")!;

        var initial = "This README contains teh typo.\n";
        await File.WriteAllTextAsync(Path.Combine(sandbox.Project, "README.md"), initial, new UTF8Encoding(false));
        var prompt = "Apply the user's bounded text task. FILES YOU OWN: README.md\nORIGINAL USER GOAL:\nFix the typo in README.md.\n";
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var result = await adapter.RunAsync(core.Registry.DetectionForRun("codex"), new AgentInvocation
        {
            Prompt = prompt,
            WorkingDirectory = sandbox.Project,
            AllowWrites = true,
            AllowCommands = false,
        }, CancellationToken.None);

        var path = Path.Combine(sandbox.Project, "README.md");
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.True(result.Success, result.Reason);
        var expected = Encoding.UTF8.GetBytes("written by codex: مرحبا ✓ café\n");
        return (sandbox.FakeLog().Length, bytes.SequenceEqual(expected), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(), System.Diagnostics.Stopwatch.GetElapsedTime(started));
    }

    private static async Task<(int Invocations, bool ArtifactVerified, string ArtifactSha256, TimeSpan Elapsed)> RunEngineFixture(string name, bool plannedDepartment, bool decide = false)
    {
        using var sandbox = new Sandbox(name);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var member = Assert.Single(members);
        if (plannedDepartment)
        {
            sandbox.LeaderPlans(
                """{"goal_status":"CONTINUE","reason":"One bounded edit.","tasks":[{"id":"edit","title":"Fix README typo","objective":"Fix the typo in README.md.","executor":"Codex","dependencies":[],"affected_files":["README.md"]}]}""",
                """{"goal_status":"COMPLETE","reason":"The task finished.","verification":"README.md checked.","tasks":[]}""");
        }

        await File.WriteAllTextAsync(Path.Combine(sandbox.Project, "README.md"), "This README contains teh typo.\n", new UTF8Encoding(false));
        var options = EngineOptions(sandbox, core, member, Intent(), new CollaborationBudget());
        if (plannedDepartment)
            options = CopyWithDepartment(options, JobTeamCatalog.Get("software-builder")!, new(ExecutionShape.Planned, [], [], false));
        var engine = new RequestEngine(options, core.Registry, new ScriptedHost(), new SessionStore(core.Platform.Paths.Sessions));
        if (decide)
            Assert.Equal(CollaborationStrategy.SingleAgent, CollaborationExecution.Decide(Intent(), [], maxParallel: 3, isolatedText: true).Strategy);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var session = await engine.RunAsync(CancellationToken.None);

        var path = Path.Combine(sandbox.Project, "README.md");
        var expected = Encoding.UTF8.GetBytes("written by codex: مرحبا ✓ café\n");
        Assert.Equal(SessionStatus.Complete, session.Status);
        if (plannedDepartment) Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
        else
        {
            var completed = Assert.Single(session.Tasks, task => task.State == TaskState.Done);
            Assert.NotNull(completed.Contract);
            Assert.Equal("codex", completed.Contract.AssignedAgent);
            Assert.Contains("README.md", completed.Contract.OwnedPaths);
            Assert.NotEmpty(completed.Contract.AcceptanceCriteria);
            Assert.NotEmpty(completed.Contract.CompletionEvidence);
            Assert.Contains(completed.Objective, completed.Contract.AcceptanceCriteria[0]);
            Assert.Contains("not independently assessed", completed.Contract.CompletionEvidence, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Not independently assessed", completed.Contract.ObjectiveAssessment);
            var restored = new SessionStore(core.Platform.Paths.Sessions).Load(session.Id);
            Assert.NotNull(restored);
            Assert.Single(restored.Tasks, task => task.State == TaskState.Done
                && task.Contract is { } contract && contract.CompletionEvidence.Length > 0);
            Assert.Single(restored.Dispatches);
        }
        var bytes = await File.ReadAllBytesAsync(path);
        return (sandbox.FakeLog().Length, File.Exists(path) && bytes.SequenceEqual(expected), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(), System.Diagnostics.Stopwatch.GetElapsedTime(started));
    }

    private static RequestOptions EngineOptions(Sandbox sandbox, Trex.Core.TrexCore core, TeamMember member, RequestIntent intent, CollaborationBudget budget) => new()
    {
        Project = sandbox.Project,
        Request = "Fix the typo in README.md.",
        Members = [member],
        Leader = member,
        Intent = intent,
        Permissions = core.Settings.Permissions,
        Capabilities = CapabilityRouting.Plan(intent, [member], core.Settings.Permissions, [], OperatingSystem.IsWindows()),
        ProjectWritesAllowed = true,
        AskBeforeWrites = false,
        AllowCommands = false,
        MaxParallel = 3,
        AgentTimeout = TimeSpan.FromSeconds(30),
        Budget = budget,
    };

    private static RequestOptions CopyWithDepartment(RequestOptions options, JobTeam team, DepartmentRun run) => new()
    {
        Project = options.Project, Request = options.Request, Members = options.Members, Leader = options.Leader,
        Intent = options.Intent, Permissions = options.Permissions, Capabilities = options.Capabilities,
        ProjectWritesAllowed = options.ProjectWritesAllowed, AskBeforeWrites = options.AskBeforeWrites,
        AllowCommands = options.AllowCommands, MaxParallel = options.MaxParallel, AgentTimeout = options.AgentTimeout,
        Budget = options.Budget, Department = team, DepartmentRun = run,
    };

    private static async Task<(Sandbox Sandbox, Session Session)> RunQuestionBudgetAsync(string name, CollaborationBudget budget, Action? prepare = null)
    {
        var sandbox = new Sandbox(name);
        var core = sandbox.Core();
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["codex"]));
        var intent = new RequestIntent(RequestKind.Question, NeededCapability.None, "Budget fixture");
        var options = new RequestOptions
        {
            Project = sandbox.Project,
            Projectless = true,
            Request = "What is one bounded fact?",
            Members = [member],
            Leader = member,
            Intent = intent,
            Permissions = core.Settings.Permissions,
            ValidateSkillsForDispatch = _ => { prepare?.Invoke(); return new HashSet<string>(); },
            Budget = budget,
            AllowCommands = false,
        };
        var session = await new RequestEngine(options, core.Registry, new ScriptedHost(), new SessionStore(core.Platform.Paths.Sessions)).RunAsync(CancellationToken.None);
        return (sandbox, session);
    }
}
