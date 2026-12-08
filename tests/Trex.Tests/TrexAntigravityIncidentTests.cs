using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

public sealed class TrexAntigravityIncidentTests
{
    [Theory]
    [InlineData("planning-denied", -1, false)]
    [InlineData("planning-denied-after-write", -1, true)]
    [InlineData("planning-denied-exit-zero", 0, false)]
    [InlineData("planning-denied-exit-zero-after-write", 0, true)]
    public async Task Native_denial_before_execution_does_not_clear_other_possible_side_effects(string mode, int exitCode, bool inspect)
    {
        using var box = new Sandbox("agy-native-denial");
        box.Mode("agy", mode);
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["antigravity"]);
        var host = new ScriptedHost { Decide = RefuseCommands };
        var session = await core.CreateRequest(box.Project, "Build a workspace fixture", host, members, profile, [], []).RunAsync(default);
        // The denied command becomes a question that shows the whole command; refused here, so the call is not repeated.
        Assert.Contains(host.ApprovalList, request => request.Payload == "Get-ChildItem -Recurse");
        // A process exit code of -1 is reported as 255 on Linux and macOS.
        Assert.Equal(exitCode == -1 && !OperatingSystem.IsWindows() ? 255 : exitCode, Assert.Single(session.Runs).ExitCode);
        Assert.Contains("Antigravity blocked", session.Outcome!.Reason);
        Assert.Equal(inspect, Assert.Single(session.RecoveryCheckpoints).WriteInspectionRequired);
        Assert.Contains(session.Events, evt => evt.Kind == RuntimeEventKind.CommandCompleted && evt.State == "Blocked");
        Assert.Empty(session.Tasks);
        if (!inspect && exitCode == -1)
        {
            // Re-create the legacy saved representation without changing the user's historical profile.
            session.RecoveryCheckpoints[0].WriteInspectionRequired = true;
            session.Runs[0].ExitCode = -1; // the legacy record kept the raw -1 on every OS
            session.Events = session.Events.Select(evt => evt.Kind == RuntimeEventKind.CommandCompleted && evt.State == "Blocked"
                ? evt with { Kind = RuntimeEventKind.CommandStarted, State = "Failed" } : evt).ToList();
            Assert.False(RequestEngine.RequiresWriteInspection(session));
            var firstEvent = session.Events[0];
            session.Events.RemoveAt(0);
            Assert.True(RequestEngine.RequiresWriteInspection(session));
            session.Events.Insert(0, firstEvent);
            session.Events.Add(new() { Kind = RuntimeEventKind.FileChanged, Path = "fixture.txt" });
            Assert.True(RequestEngine.RequiresWriteInspection(session));
        }
    }

    [Fact]
    public async Task Consecutive_turns_keep_context_and_recover_from_a_permission_denial()
    {
        using var box = new Sandbox("agy-three-turns");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["antigravity"]);
        async Task<Session> Turn(string message, Session? previous = null) =>
            await core.CreateRequest(box.Project, message, new ScriptedHost(), members, profile, [], [],
                previousContext: previous?.Outcome?.Reason ?? "", continuedFrom: previous?.Id ?? "").RunAsync(default);

        var first = await Turn("Hello");
        Assert.Equal(SessionStatus.Complete, first.Status);
        box.Mode("agy", "planning-denied");
        var blocked = await Turn("Build a workspace fixture", first);
        Assert.Equal(first.Id, blocked.ContinuedFrom);
        Assert.False(RequestEngine.RequiresWriteInspection(blocked));
        box.Mode("agy", "normal");
        var last = await Turn("Hello", blocked);
        Assert.Equal(blocked.Id, last.ContinuedFrom);
        Assert.Equal(SessionStatus.Complete, last.Status);
        Assert.Equal(SessionStatus.Failed, core.Sessions.Load(blocked.Id)!.Status);
        Assert.Empty(Directory.EnumerateFiles(box.Project, "*.txt"));
    }

    [Fact]
    public async Task Exit_zero_permission_denial_for_an_unchanged_bounded_write_task_allows_manual_recovery()
    {
        using var box = new Sandbox("agy-execution-denial");
        box.Mode("agy", "execution-denied-exit-zero");
        box.LeaderPlans("""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"write","title":"Write fixture","objective":"Create fixture.txt","executor":"Antigravity","dependencies":[],"affected_files":["fixture.txt"]}]}""");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Create fixture.txt", new ScriptedHost { Decide = RefuseCommands },
            core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []).RunAsync(default);

        var run = Assert.Single(session.Runs, item => item.TaskId.Length > 0);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(nameof(RunOutcome.Failed), run.Outcome);
        Assert.Contains("Antigravity blocked", run.Reason);
        Assert.Equal(nameof(AgentAvailabilityState.PermissionBlocked), Assert.Single(session.RecoveryCheckpoints).Availability);
        Assert.False(RequestEngine.RequiresWriteInspection(session));
        Assert.False(File.Exists(Path.Combine(box.Project, "fixture.txt")));
    }

    [Fact]
    public async Task A_blocked_Step_1_moves_to_another_enabled_agent_instead_of_blocking_the_plan()
    {
        using var box = new Sandbox("agy-step1-failover");
        box.Mode("agy", "execution-denied-exit-zero");
        box.LeaderPlans("""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"brief","title":"Develop brief","objective":"ROLE: planner\nWrite brief.txt","executor":"Antigravity","dependencies":[],"affected_files":["brief.txt"]}]}""");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity", "codex"]), profile, [], []).RunAsync(default);

        var task = Assert.Single(session.Tasks);
        Assert.NotEqual(TaskState.Blocked, task.State);
        Assert.Contains(session.Events, item => item.Title.Contains("Authorized continuation with", StringComparison.Ordinal) || item.Title.Contains("takes over", StringComparison.Ordinal)
            || item.Detail.Contains("takes over", StringComparison.Ordinal));
    }

    /// <summary>Refuses only the "Allow this command?" question, so a denied command is not repeated.</summary>
    private static ApprovalDecision? RefuseCommands(ApprovalRequest request) => request.Title == "Allow this command?" ? ApprovalDecision.Deny : null;

    [Fact]
    public void Full_Access_gives_every_role_the_same_session_allow_rules()
    {
        var invocation = new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowCommands = true, AllowNativeWorkspaceAutonomy = true, AllowAnyCommand = true, ControlBridgeAvailable = true };
        var settings = AntigravityAdapter.SettingsFor(invocation);
        Assert.Contains("command(*)", settings);
        Assert.Contains("mcp(trex_control/", settings);
        // Without the grant (no any-command, Standard level) only the shared list is allowed.
        Assert.DoesNotContain("command(*)", AntigravityAdapter.SettingsFor(invocation with { AllowNativeWorkspaceAutonomy = false, AllowAnyCommand = false }));
        // The workspace grant alone (a build that runs commands) keeps the shared allowlist; only Full Access widens it.
        Assert.DoesNotContain("command(*)", AntigravityAdapter.SettingsFor(invocation with { AllowAnyCommand = false }));
    }

    [Fact]
    public async Task Exit_zero_without_a_response_or_denial_remains_no_result()
    {
        using var box = new Sandbox("agy-empty-exit-zero");
        box.Mode("agy", "empty-exit-zero");
        var core = box.Core();
        var result = await core.Registry.Get("antigravity")!.RunAsync(core.Registry.DetectionForRun("antigravity"),
            new() { Prompt = "Fixture", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(10) }, default);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(RunOutcome.NoResult, result.Outcome);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Native_conversation_is_restored_only_for_the_same_pinned_chat_scope()
    {
        using var box = new Sandbox("agy-native-chat");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var member = Assert.Single(core.BuildMembers(profile, agentIds: ["antigravity"])) with { Model = "fixture-model-high" };
        Task<Session> Turn(TeamMember responder, string from = "") =>
            core.CreateRequest(box.Project, "Hello", new ScriptedHost(), [responder], profile, [], [],
                continuedFrom: from, mode: ChatMode.Auto).RunAsync(default);

        var first = await Turn(member);
        var run = Assert.Single(first.Runs);
        Assert.True(run.NativeConversationId == Guid.Parse("dd96958f-22bf-4f56-8c92-cd86a0cccb71"),
            $"Status: {first.Status}, purpose: {run.Purpose}, model: {run.Model}, result: {run.Outcome}, reason: {run.Reason}\n{string.Join("\n", box.FakeLog())}");
        Assert.DoesNotContain("--conversation", run.CommandLine);
        var continued = await Turn(member, first.Id);
        Assert.Contains("--conversation " + run.NativeConversationId, Assert.Single(continued.Runs).CommandLine);
        var changed = await Turn(member with { Model = "fixture-model-low" }, continued.Id);
        Assert.DoesNotContain("--conversation", Assert.Single(changed.Runs).CommandLine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Workspace_autonomy_uses_auto_mode_without_forcing_the_sandbox(bool commands)
    {
        var args = AntigravityAdapter.BuildArguments(new() { Prompt = "", WorkingDirectory = "fixture",
            AllowWrites = true, AllowCommands = commands, AllowNetwork = true, AllowNativeWorkspaceAutonomy = true }, "log");
        Assert.DoesNotContain("--sandbox", args);
        Assert.Equal("auto", args[args.IndexOf("--mode") + 1]);
        Assert.DoesNotContain("accept-edits", args);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
    }

    [Theory]
    [InlineData("1.0.0", false, "could not be verified")]
    public async Task Unsupported_workspace_mode_is_rejected_before_starting_the_provider(string version, bool externalSkill, string reason)
    {
        using var box = new Sandbox("agy-workspace-preflight");
        var core = box.Core();
        var result = await core.Registry.Get("antigravity")!.RunAsync(core.Registry.DetectionForRun("antigravity") with { Version = version },
            new()
            {
                Prompt = "Fixture", WorkingDirectory = box.Project, AllowWrites = true, AllowCommands = false,
                AllowNativeWorkspaceAutonomy = true,
                Skills = externalSkill ? [new("fixture", "Fixture", "", box.Root, "Fixture")] : [],
            }, default);
        Assert.Equal(AgentAvailabilityState.AdapterConfigurationError, result.Failure?.State);
        Assert.Contains(reason, result.Reason);
        Assert.Equal(0, result.Pid);
        Assert.Empty(box.FakeLog());
    }

    [Fact]
    public void External_skills_or_mcp_servers_use_the_normal_route_instead_of_failing_the_request()
    {
        // The sandboxed workspace mode is project-only. A request with an outside skill folder keeps running in the
        // normal Antigravity mode rather than being rejected; native permission rules still apply there.
        var plain = new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false, AllowNativeWorkspaceAutonomy = true };
        Assert.True(AntigravityAdapter.UsesWorkspaceMode(plain));
        // Full Access carries through even when a skill is supplied: the skill folder is added to the workspace read-only.
        Assert.True(AntigravityAdapter.UsesWorkspaceMode(new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false,
            AllowNativeWorkspaceAutonomy = true, Skills = [new("fixture", "Fixture", "", "outside", "Fixture")] }));
        // Without the grant, a skill keeps the request on the normal route.
        Assert.False(AntigravityAdapter.UsesWorkspaceMode(new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false,
            Skills = [new("fixture", "Fixture", "", "outside", "Fixture")] }));
        // Connected MCP servers no longer move the run off auto mode: the grant applies with or without them.
        Assert.True(AntigravityAdapter.UsesWorkspaceMode(new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false,
            AllowNativeWorkspaceAutonomy = true, McpServers = [new McpServerSpec("x", "x", [], new Dictionary<string, string>())] }));
    }

    [Fact]
    public async Task Authorized_file_only_run_uses_the_default_mode_with_file_tool_rules()
    {
        using var box = new Sandbox("agy-file-only-version");
        var core = box.Core();
        var detection = core.Registry.DetectionForRun("antigravity") with { Version = "" };
        var result = await core.Registry.Get("antigravity")!.RunAsync(detection, new()
        {
            Prompt = "T-Rex direct reply. Fixture",
            WorkingDirectory = box.Project,
            AllowWrites = true,
            AllowCommands = false,
        }, default);

        Assert.True(result.Success, result.Reason);
        // Standard access keeps agy's own default mode with session allow rules: no forced accept-edits and no forced sandbox.
        Assert.DoesNotContain("accept-edits", result.CommandLine);
        Assert.DoesNotContain("--sandbox", result.CommandLine);
        Assert.Contains("--settings", result.CommandLine);
        Assert.DoesNotContain("--dangerously-skip-permissions", result.CommandLine);
    }

    [Fact]
    public async Task Capacity_error_uses_bounded_same_provider_retries()
    {
        using var box = new Sandbox("agy-capacity");
        box.Mode("agy", "capacity-503");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Hello", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []);
        var session = await engine.RunAsync(default);
        Assert.Equal(3, session.Dispatches.Count);
        Assert.All(session.Dispatches, dispatch => Assert.Equal("antigravity", dispatch.AgentId));
        Assert.Contains(session.RecoveryCheckpoints, item => item.Availability == nameof(AgentAvailabilityState.TemporarilyUnavailable));
        Assert.False(SessionStatusText.IsActive(session.Status));
    }

    [Theory]
    [InlineData("init-exit2", "Initialization")]
    [InlineData("result-exit2", "Initialization")]
    [InlineData("tool-exit2", "Execution")]
    public async Task Exit_two_retains_stage_public_diagnostics_and_does_not_invent_cause(string mode, string stage)
    {
        using var box = new Sandbox("agy-incident"); box.Mode("agy", mode); var core = box.Core();
        var events = new List<AgentActivity>();
        var result = await core.Registry.Get("antigravity")!.RunAsync(core.Registry.DetectionForRun("antigravity"),
            new() { Prompt = "T-Rex direct reply. Synthetic incident fixture", WorkingDirectory = box.Project, Timeout = TimeSpan.FromSeconds(10),
                AllowWrites = true, OnActivity = events.Add }, default);
        Assert.False(result.Success); Assert.Equal(2, result.ExitCode); Assert.Equal(stage, result.FailureStage);
        Assert.DoesNotContain("{", result.Reason); Assert.DoesNotContain("quota", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(RunOutcome.AuthRequired, result.Outcome);
        Assert.Contains(events, item => item.NativeType == "provider_initialization");
        Assert.Contains("fixture transport closed", result.Diagnostics); Assert.DoesNotContain("never-retain-this-secret", result.Diagnostics);
        Assert.DoesNotContain("PRIVATE_SENTINEL", result.Diagnostics);
        Assert.DoesNotContain("PRIVATE_STDERR_SENTINEL", result.Diagnostics); Assert.DoesNotContain("PRIVATE_STDERR_SENTINEL", result.Reason);
        if (mode == "result-exit2") { Assert.Contains("permission exchange unsupported", result.Reason); Assert.Equal(17, result.Usage!.InputTokens); }
        if (mode == "tool-exit2")
        {
            Assert.True(result.SideEffectsPossible);
            Assert.Contains(events, item => item.EventKind == RuntimeEventKind.FileRead && item.Path == "src/game.js" && item.State == "Completed");
            Assert.Contains(events, item => item.EventKind == RuntimeEventKind.CommandCompleted && item.Detail.Contains("fixture test output"));
            Assert.Contains(events, item => item.EventKind == RuntimeEventKind.CommandCompleted && item.Seconds == 2.3 && item.Command == "npm test" && item.Stdout is null);
        }
    }

    [Fact]
    public async Task Failed_execution_keeps_checkpoint_and_diagnostics_after_restart_and_accepts_a_new_task()
    {
        using var box = new Sandbox("agy-failure-journey"); box.Mode("agy", "tool-exit2");
        var core = box.Core(); core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Make this game faster on a slow laptop", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []);
        var failed = await engine.RunAsync(default);
        Assert.False(SessionStatusText.IsActive(failed.Status)); Assert.Equal(SessionStatus.Failed, failed.Status);
        Assert.Contains(failed.Events, item => item.NativeType == "provider_initialization");
        Assert.Contains(failed.Events, item => item.Kind == RuntimeEventKind.CommandCompleted && item.Command == "npm test");
        Assert.Contains(failed.RecoveryCheckpoints, item => item.WriteInspectionRequired && item.Objective.Contains("game"));
        Assert.All(failed.Runs, item => Assert.Equal("Execution", item.FailureStage));
        var restored = box.Core().Sessions.Load(failed.Id)!;
        Assert.Equal(failed.Request, restored.Request); Assert.Equal(failed.Status, restored.Status);
        Assert.Contains(restored.Runs, item => item.Diagnostics.Contains("fixture transport closed"));
        Assert.Contains(restored.RecoveryCheckpoints, item => item.WriteInspectionRequired);
        box.Mode("agy", "normal");
        var next = core.CreateRequest(box.Project, "Hello", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []);
        var completed = await next.RunAsync(default);
        Assert.Equal(SessionStatus.Complete, completed.Status); Assert.NotEqual(failed.Id, completed.Id);
        Assert.Equal(SessionStatus.Failed, core.Sessions.Load(failed.Id)!.Status);
    }

    [Fact]
    public void Recovery_inspection_rejects_prompt_only_readonly_providers_and_keeps_native_Codex_sandbox()
    {
        using var box = new Sandbox("inspection-policy"); var core = box.Core(); var profile = core.SettingsStore.LoadProject(box.Project);
        var rejected = Assert.Throws<InvalidOperationException>(() => core.CreateRequest(box.Project, "Inspect the failure", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], [], inspectionOnly: true));
        Assert.Contains("enforces read-only", rejected.Message);
        var engine = core.CreateRequest(box.Project, "Inspect the failure", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], inspectionOnly: true);
        Assert.Equal(Trex.Core.Orchestration.RequestKind.Question, engine.Intent.Kind);
        Assert.Equal("ask", engine.Session.Mode); Assert.Empty(engine.Session.Skills);
        // Crash-recovery inspection is read-only at every level, including Full Access, because it must not replay a write.
        var args = CodexAdapter.BuildArguments(new() { Prompt = "Inspect only", WorkingDirectory = box.Project, AllowWrites = false, AllowCommands = false, RecoveryReadOnly = true, NativeAccess = NativeAccessLevel.Full }, "last.txt");
        Assert.Equal("read-only", args[args.IndexOf("--sandbox") + 1]);
        Assert.Contains("features.shell_tool=false", args);
        // Least privilege below Full Access: a normal call that plans no writes is launched read-only as well. Full Access is where nothing is
        // narrowed, because the user granted everything explicitly.
        var normal = CodexAdapter.BuildArguments(new() { Prompt = "Answer", WorkingDirectory = box.Project, AllowWrites = false, AllowCommands = false }, "last.txt");
        Assert.Equal("read-only", normal[normal.IndexOf("--sandbox") + 1]);
        var fullAccess = CodexAdapter.BuildArguments(new() { Prompt = "Answer", WorkingDirectory = box.Project, AllowWrites = false, AllowCommands = false, NativeAccess = NativeAccessLevel.Full }, "last.txt");
        Assert.Equal("danger-full-access", fullAccess[fullAccess.IndexOf("--sandbox") + 1]);
        Assert.DoesNotContain("features.shell_tool=false", normal);
        Assert.DoesNotContain("features.shell_tool=false",
            CodexAdapter.BuildArguments(new() { Prompt = "Run authorized commands", WorkingDirectory = box.Project, AllowCommands = true }, "last.txt"));
    }

    [Fact]
    public void Failed_history_save_is_visible_without_corrupting_outcome_and_retry_clears_warning()
    {
        using var box = new Sandbox("history-failure"); var root = Path.Combine(box.Root, "blocked-history"); File.WriteAllText(root, "blocked");
        var store = new SessionStore(root); var session = new Session { Status = SessionStatus.Complete, Outcome = new() { Reason = "Completed evidence retained" } };
        Assert.False(store.Save(session)); Assert.NotEmpty(session.PersistenceWarning);
        Assert.Equal(SessionStatus.Complete, session.Status); Assert.Equal("Completed evidence retained", session.Outcome.Reason);
        File.Delete(root); Assert.True(store.Save(session)); Assert.Empty(session.PersistenceWarning);
        Assert.Equal(SessionStatus.Complete, store.Load(session.Id)!.Status);
    }
}
