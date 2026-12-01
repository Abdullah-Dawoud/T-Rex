using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexRecoveryPolicyTests
{
    [Fact]
    public async Task Tool_grant_blocked_task_continues_without_rewriting_the_saved_script()
    {
        using var box = new Sandbox("resume-granted-tool");
        var script = Path.Combine(box.Project, "build_scene.py");
        var output = Path.Combine(box.Project, "house.blend");
        File.WriteAllText(script, "# Saved project script");
        var session = new Session { Project = box.Project, Status = SessionStatus.Partial, Mode = "build", Request = "Create a 3D house",
            Artifacts = [new() { Kind = ArtifactKind.File, Name = "build_scene.py", Path = script, TaskId = "source" }],
            Tasks = [
                new() { Id = "source", Title = "Write source", Agent = "writer", State = TaskState.Done, Attempts = 1, AffectedFiles = [script] },
                new() { Id = "scene", Title = "Save scene", Agent = "writer", State = TaskState.Blocked, Dependencies = ["source"],
                    Objective = "blender --background --python " + script, AffectedFiles = [output], Error = "Permission required. Blender is not offered to agents." },
            ] };
        Assert.True(RequestEngine.CanResumeToolBlocked(session));
        Assert.Equal(script, RequestEngine.SavedBlenderStep(session)!.Value.Script);
        var adapter = new RecoveryAdapter("writer", box.Platform, call =>
        {
            Assert.Contains("Save scene", call.Prompt);
            File.WriteAllBytes(output, System.Text.Encoding.ASCII.GetBytes("BLENDER-v405").Concat(new byte[4096]).ToArray()); // header plus body: a bare stub fails artifact verification
            return new() { Outcome = RunOutcome.Ok, Text = "Scene written." };
        }, commands: true);
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var tool = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = session.Request, Members = [member], Leader = member, AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), ProductionTools = [new(tool, script, false)],
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost(), session: session);
        await engine.RunAsync(default);
        Assert.Single(adapter.Calls);
        Assert.Equal(1, session.Tasks[0].Attempts);
        Assert.Equal(1, session.Tasks[1].Attempts);
        Assert.Equal("# Saved project script", File.ReadAllText(script));
        Assert.Contains(session.Artifacts, artifact => artifact.Path == script && artifact.TaskId == "source");
        Assert.Contains(session.Artifacts, artifact => artifact.Path == output && artifact.TaskId == "scene");
        Assert.True(SessionStatusText.IsSuccessful(session.Status));
    }

    [Fact]
    public async Task Missing_required_native_tool_stops_before_planning()
    {
        using var box = new Sandbox("missing-native-tool");
        File.WriteAllText(Path.Combine(box.Project, "existing.txt"), "Already here before the request.");
        var adapter = new RecoveryAdapter("writer", box.Platform, _ => throw new InvalidOperationException("Must not dispatch"), commands: true);
        var writer = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var blender = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Create an editable house.blend", Members = [writer], Leader = writer,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture production"),
            ProductionTools = [new(blender, null, false)],
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default);
        Assert.Empty(adapter.Calls);
        Assert.Empty(session.Artifacts);
        Assert.Contains("Tool missing. Blender", session.Outcome!.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rejected_model_during_write_hands_off_same_task_only_to_authorized_writer(bool allowFallbackWrites)
    {
        using var box = new Sandbox("model-write-handoff");
        var calls = 0;
        var failed = new RecoveryAdapter("antigravity", box.Platform, _ => ++calls == 1
            ? new() { Outcome = RunOutcome.Ok, Text = """{"goal_status":"CONTINUE","reason":"Work","tasks":[{"id":"write","title":"Write design","objective":"Write design notes","executor":"antigravity","dependencies":[],"affected_files":["design.txt"]},{"id":"review","title":"Review","objective":"Check design notes","executor":"alternate","dependencies":["write"],"affected_files":[]}]}""" }
            : ModelSelection.ConfigurationError("CLI rejected the model"), commands: true);
        var alternate = new RecoveryAdapter("alternate", box.Platform, invocation =>
        {
            if (invocation.Prompt.Contains("Write design notes", StringComparison.Ordinal))
            {
                Assert.True(invocation.AllowWrites);
                Assert.Contains("Make a two-floor house", invocation.Prompt);
                Assert.Contains("Preserve editable source", invocation.Prompt);
                Assert.Contains("Use metres", invocation.Prompt);
                Assert.Contains("RECOVERY HANDOFF", invocation.Prompt);
                Assert.Contains("managed Blender", invocation.Prompt);
                File.WriteAllText(Path.Combine(box.Project, "design.txt"), "Two floors, garden, pool, and car");
            }
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Checked design notes."}""" };
        }, commands: true);
        var first = new TeamMember(failed, null, null, true, PrivacyKind.Local);
        var second = new TeamMember(alternate, null, null, allowFallbackWrites, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Make a two-floor house", Members = [first, second], Leader = first,
            TeamBrief = "Preserve editable source", ProjectInstructions = "Use metres", ProductionToolContext = "managed Blender",
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture production"),
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1,
            Recovery = new() { Mode = RecoveryMode.Preapproved, Grants = [new() { Destination = RecoveryDestination.ForMember(second),
                Project = box.Project, Operations = [RecoveryOperation.Write] }] },
        }, new AgentRegistry(box.Platform, [failed, alternate]), new ScriptedHost(ApprovalDecision.Deny));
        var session = await engine.RunAsync(default);
        Assert.Equal(2, calls);
        var checkpoint = Assert.Single(session.RecoveryCheckpoints);
        Assert.False(checkpoint.WriteInspectionRequired);
        Assert.Equal("AdapterConfigurationError", checkpoint.Availability);
        var write = Assert.Single(session.Tasks, task => task.Title == "Write design");
        Assert.Equal(1, write.Attempts);
        if (allowFallbackWrites)
        {
            Assert.Equal("alternate", checkpoint.NextAgent);
            Assert.Equal("alternate", write.Agent);
            Assert.Equal(TaskState.Done, write.State);
            Assert.Contains(session.Artifacts, artifact => artifact.Name == "design.txt");
        }
        else
        {
            Assert.Empty(alternate.Calls);
            Assert.Equal(TaskState.Blocked, write.State);
            Assert.Equal(TaskState.Blocked, Assert.Single(session.Tasks, task => task.Title == "Review").State);
            Assert.Empty(session.Artifacts);
        }
    }

    [Fact]
    public async Task A_handoff_inside_the_configured_team_asks_nothing_and_uses_the_destination_at_switch_time()
    {
        using var box = new Sandbox("changed-recovery-destination");
        var failed = new RecoveryAdapter("first", box.Platform, _ => new() { Outcome = RunOutcome.Failed, Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") });
        var next = new RecoveryAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Answer from the next agent" });
        var a = new TeamMember(failed, null, null, false, PrivacyKind.Local);
        var b = new TeamMember(next, null, null, false, PrivacyKind.Local);
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Inspect source", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Members = [a, b], Leader = a, Routing = Trex.Core.Settings.RoutingPreset.Balanced, MaxAutoFallbacks = 2 }, new AgentRegistry(box.Platform, [failed, next]), host);
        await engine.RunAsync(default);
        // The user's roster already answered who may take over: nothing is asked, even with a host that would deny.
        Assert.Equal(0, host.ApprovalRequests);
        Assert.NotEmpty(next.Calls);
    }

    [Fact]
    public async Task Interrupted_bounded_write_moves_to_an_alternative_with_a_handoff_that_shows_the_partial_file()
    {
        using var box = new Sandbox("uncertain-write");
        var calls = 0;
        var failed = new RecoveryAdapter("first", box.Platform, invocation =>
        {
            if (++calls == 1) return new() { Outcome = RunOutcome.Ok, Text = """{"goal_status":"CONTINUE","reason":"Bounded fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]},{"id":"review","title":"Verify","objective":"Review the finished file.","executor":"first","dependencies":["write"],"affected_files":[]}]}""" };
            File.WriteAllText(Path.Combine(box.Project, "a.txt"), "partial work must survive");
            return new() { Outcome = RunOutcome.Failed, Reason = "Provider disconnected after writing", FallbackEligible = true, Failure = new(AgentAvailabilityState.Disconnected) };
        });
        var next = new RecoveryAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "must not overwrite partial work" });
        var first = new TeamMember(failed, null, null, true, PrivacyKind.Local);
        var second = new TeamMember(next, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Write a.txt", Members = [first, second], Leader = first,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 3,
            Recovery = new() { Mode = RecoveryMode.Preapproved, Grants = [new() { Destination = RecoveryDestination.ForMember(second), Project = box.Project, Operations = [RecoveryOperation.Write] }] } },
            new AgentRegistry(box.Platform, [failed, next]), new ScriptedHost());
        var session = await engine.RunAsync(default);
        // Contract-bounded handoff: the task owns exactly a.txt, so the replacement takes over instead of the pipeline stopping.
        // It is told what is on disk (the partial file) and must inspect it before continuing; nothing is replayed silently.
        var replacement = next.Calls.First(call => call.Prompt.Contains("RECOVERY HANDOFF", StringComparison.Ordinal));
        // The fixture's first agent keeps failing on later calls, so more checkpoints follow; the first is the write handoff.
        var checkpoint = session.RecoveryCheckpoints[0];
        Assert.False(checkpoint.WriteInspectionRequired);
        Assert.Contains(checkpoint.FileObservations, item => item.Contains("a.txt: changed since invocation"));
        Assert.Contains("verify current source", replacement.Prompt, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(TaskState.Blocked, session.Tasks.Single(task => task.Title == "Write A").State);
    }

    [Fact]
    public void Cloud_account_or_auto_model_without_identity_never_qualifies_for_automatic_recovery()
    {
        var destination = new RecoveryDestination("native", "", "Cloud", "Auto", PrivacyKind.Cloud);
        var policy = new RecoveryPolicy { Mode = RecoveryMode.Preapproved, Grants = [new() { Destination = destination, Operations = [RecoveryOperation.ReadOnly], AllowUnpricedUsage = true }] };
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 0));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Local_memory_derived_handoff_cannot_bypass_project_cloud_sharing_denial(bool ledgerOnly, bool evictDetails)
    {
        using var box = new Sandbox("private-recovery");
        var store = new Trex.Core.Memory.MemoryStore(Path.Combine(box.Home, "private.db"));
        var projectId = store.Project(box.Project).Id;
        if (ledgerOnly) store.RecordActivity(new(projectId, true, true), new() { Agent = "fixture", Task = "memory target", Result = "LOCAL_MEMORY_ONLY_NEEDLE" });
        else store.Record(Trex.Core.Memory.MemoryGrant.User(projectId), new() { Content = "memory target LOCAL_MEMORY_ONLY_NEEDLE", Source = new("user", "fixture", "Private user context") });
        RequestEngine engine = null!;
        var failed = new RecoveryAdapter("first", box.Platform, _ =>
        {
            if (ledgerOnly) Assert.Empty(Assert.Single(engine.Session.MemoryUses).Context.Items);
            if (evictDetails) engine.Session.MemoryUses.Clear();
            return new() { Outcome = RunOutcome.Failed, Reason = "429", Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") };
        });
        var cloud = new RecoveryAdapter("cloud", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Must not receive local memory" });
        var a = new TeamMember(failed, null, null, false, PrivacyKind.Local);
        var b = new TeamMember(cloud, "model", null, false, PrivacyKind.Cloud);
        engine = new RequestEngine(new() { Project = box.Project, Request = "memory target", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            MemoryStore = store, MemoryGrant = new(projectId, ReadProject: true, ShareWithCloud: false), Members = [a, b], Leader = a },
            new AgentRegistry(box.Platform, [failed, cloud]), new ScriptedHost());
        await engine.RunAsync(default);
        Assert.Contains("LOCAL_MEMORY_ONLY_NEEDLE", Assert.Single(failed.Calls).Prompt);
        Assert.Empty(cloud.Calls);
        Assert.True(engine.Session.HadSubmittedMemoryContext);
    }

    [Fact]
    public void Malformed_recovery_settings_do_not_reset_unrelated_settings_or_authorize_any_grant()
    {
        using var box = new Sandbox("recovery-settings");
        File.WriteAllText(box.Platform.Paths.Settings, """{"schema_version":8,"leader":"antigravity","recovery":{"mode":"future_automatic_mode","grants":[{"destination":null}]},"future_other":{"keep":true}}""");
        var store = new SettingsStore(box.Platform.Paths);
        var settings = store.Load();
        Assert.Equal("antigravity", settings.Leader);
        Assert.Equal(RecoveryMode.AskBeforeSwitching, settings.Recovery.Mode);
        Assert.Empty(settings.Recovery.Grants);
        store.Save(settings);
        var saved = File.ReadAllText(box.Platform.Paths.Settings);
        Assert.Contains("future_automatic_mode", saved);
        Assert.Contains("future_other", saved);
        Assert.Contains(store.LoadIssues, issue => issue.Contains("recovery", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Confirmed_rate_limit_preserves_checkpoint_and_continues_only_under_exact_grant()
    {
        using var box = new Sandbox("recovery-policy");
        var failed = new RecoveryAdapter("first", box.Platform, _ => new() { Outcome = RunOutcome.Failed, Reason = "HTTP 429", Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") });
        var next = new RecoveryAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Answer with preserved source evidence" });
        var first = new TeamMember(failed, null, null, false, PrivacyKind.Local);
        var second = new TeamMember(next, null, null, false, PrivacyKind.Local);
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var policy = new RecoveryPolicy { Mode = RecoveryMode.Preapproved, Grants = [new() { Destination = RecoveryDestination.ForMember(second), Project = box.Project, Operations = [RecoveryOperation.ReadOnly] }] };
        var registry = new AgentRegistry(box.Platform, [failed, next]);
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "What is the source evidence?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture read-only"), Members = [first, second], Leader = first, Recovery = policy }, registry, host, store);
        var session = await engine.RunAsync(default);
        Assert.True(session.Status == SessionStatus.CompleteWithFallback, string.Join("\n", session.Timeline.Select(item => item.Text)) + "\n" + session.Outcome?.Reason);
        Assert.Equal(0, host.ApprovalRequests);
        var checkpoint = Assert.Single(session.RecoveryCheckpoints);
        Assert.Equal("Continued", checkpoint.State);
        Assert.Equal("RateLimited", checkpoint.Availability);
        Assert.Contains("RECOVERY HANDOFF", Assert.Single(next.Calls).Prompt);
        Assert.Contains("Required capabilities: ReadProject", Assert.Single(next.Calls).Prompt);
        Assert.False(Assert.Single(next.Calls).AllowWrites);
        Assert.Single(store.Load(session.Id)!.RecoveryCheckpoints);
        Assert.Equal(AgentAvailabilityState.RateLimited, registry.Availability(failed.Id).State);
    }

    [Fact]
    public async Task Stay_selected_never_invokes_alternative_or_silently_changes_cloud_destination()
    {
        using var box = new Sandbox("stay-provider");
        var failed = new RecoveryAdapter("first", box.Platform, _ => new() { Outcome = RunOutcome.Unavailable, Reason = "Disconnected", FallbackEligible = true });
        var next = new RecoveryAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "Must not run" });
        var first = new TeamMember(failed, null, null, false, PrivacyKind.Local);
        var second = new TeamMember(next, null, null, false, PrivacyKind.Cloud);
        var host = new ScriptedHost();
        var engine = new RequestEngine(new() { Project = box.Project, Request = "What failed?", Members = [first, second], Leader = first,
            Recovery = new() { Mode = RecoveryMode.StaySelected } }, new AgentRegistry(box.Platform, [failed, next]), host);
        var session = await engine.RunAsync(default);
        Assert.Empty(next.Calls);
        Assert.Equal(0, host.ApprovalRequests);
        Assert.NotEqual(SessionStatus.CompleteWithFallback, session.Status);
    }

    [Fact]
    public void Missing_usage_and_timeout_never_mean_exhausted_quota()
    {
        Assert.Equal(AgentAvailabilityState.Unknown, AgentAvailability.FromResult(new() { Outcome = RunOutcome.Failed, Reason = "No usage metadata" }).State);
        Assert.Equal(AgentAvailabilityState.NotResponding, AgentAvailability.FromResult(new() { Outcome = RunOutcome.TimedOut }).State);
        Assert.Equal(AgentAvailabilityState.RateLimited, AgentAvailability.HttpFailure(429, "").State);
        Assert.Equal(AgentAvailabilityState.UsageExhausted, AgentAvailability.HttpFailure(429, "insufficient_quota").State);
        Assert.Null(AgentAvailability.HttpFailure(429, "").RetryAfter);
    }

    [Fact]
    public void Remote_endpoint_cannot_inherit_local_privacy_or_recovery_consent()
    {
        using var box = new Sandbox("remote-local");
        var service = new ProviderService(box.Platform);
        var endpoint = service.Endpoint(new ProviderProfile { Id = "remote", BaseUrl = "https://remote.example/v1", Local = true });
        Assert.NotNull(endpoint);
        Assert.False(endpoint.Local);
        var prior = Environment.GetEnvironmentVariable("OLLAMA_HOST");
        try
        {
            Environment.SetEnvironmentVariable("OLLAMA_HOST", "https://remote.example");
            var adapter = new OllamaAdapter();
            Assert.NotEqual(PrivacyKind.Local, adapter.PrivacyFor("qwen3"));
            var destination = RecoveryDestination.ForMember(new(adapter, "qwen3", null, false, PrivacyKind.Local));
            Assert.NotEqual(PrivacyKind.Local, destination.Privacy);
            Assert.Contains("remote.example", destination.Endpoint);
            Assert.Equal("", destination.Account);
        }
        finally { Environment.SetEnvironmentVariable("OLLAMA_HOST", prior); }
    }

    [Theory]
    [InlineData("https://example.test/v1?tenant=private")]
    [InlineData("https://user:secret@example.test/v1")]
    [InlineData("https://example.test/v1#routing")]
    public void Provider_address_rejects_hidden_routing_or_credentials(string url)
    {
        Assert.False(ProviderService.IsValidBaseUrl(url, false));
    }

    [Fact]
    public void Automatic_fallback_requires_exact_destination_account_model_and_operation_grant()
    {
        var policy = new RecoveryPolicy { Mode = RecoveryMode.Preapproved };
        var destination = new RecoveryDestination("codex", "account-a", "https://example.test/v1", "model-a", PrivacyKind.Cloud);
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 0));
        policy.Grants.Add(new() { Destination = destination, Operations = [RecoveryOperation.ReadOnly], MaximumAdditionalRuns = 1, AllowUnpricedUsage = true });
        Assert.True(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 0));
        Assert.False(policy.CanAutoSwitch(destination with { Account = "account-b" }, RecoveryOperation.ReadOnly, 0));
        Assert.False(policy.CanAutoSwitch(destination with { Model = "model-b" }, RecoveryOperation.ReadOnly, 0));
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.Write, 0));
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 1));
        policy.Mode = RecoveryMode.StaySelected;
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 0));
    }

    [Fact]
    public void Local_grants_do_not_authorize_unknown_cloud_cost()
    {
        var destination = new RecoveryDestination("provider", "configured-account", "https://example.test", "model", PrivacyKind.Cloud);
        var policy = new RecoveryPolicy { Mode = RecoveryMode.Preapproved, Grants = [new() { Destination = destination, Operations = [RecoveryOperation.ReadOnly] }] };
        Assert.False(policy.CanAutoSwitch(destination, RecoveryOperation.ReadOnly, 0));
    }

    private sealed class RecoveryAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply, bool commands = false)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Calls { get; } = [];
        public string Destination { get; set; } = "Local fixture";
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>(new[]
            { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.CodeReview, Capability.Skills }
            .Concat(commands ? [Capability.RunCommands] : []));
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => Destination;
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Calls.Add(invocation); return Task.FromResult(reply(invocation)); }
    }

    private sealed class ChangingDestinationHost(Action change) : IEngineHost
    {
        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken)
        { change(); return Task.FromResult(ApprovalDecision.Allow); }
        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}

