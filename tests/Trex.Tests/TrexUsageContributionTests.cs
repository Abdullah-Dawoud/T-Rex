using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexUsageContributionTests
{
    [Fact]
    public void Compact_history_bounds_model_entries_and_text_without_losing_numeric_counters()
    {
        var session = new Session();
        for (var index = 0; index < 81; index++)
        {
            var id = "run-" + index;
            session.Runs.Add(new() { RunId = id, Agent = "Agent", Provider = "P", Model = index == 80 ? new string('m', 2000) : "exact-model-" + index,
                ModelReported = true, Purpose = new string('x', 4000), Seconds = 1,
                Usage = new() { InputTokens = 10, OutputTokens = 1, CostUsd = 0.01m, Source = new string('s', 500), RawMetadata = new Dictionary<string, string> { ["fixture"] = new string('r', 1000) } } });
            RuntimeEvents.Append(session, new() { RunId = id, Agent = "Agent", Kind = RuntimeEventKind.SkillUsed, Source = RuntimeEventSource.Trex, Title = "Skill supplied: Fixture" });
        }
        var full = UsageLedger.Contributions(session); var compact = UsageLedger.IndexContributions(session);
        Assert.True(compact.CompactHistory); Assert.Equal(64, compact.Models.Count); Assert.Equal(18, compact.OmittedModelEntries);
        Assert.Equal(81, compact.Models.Sum(row => row.Invocations)); Assert.Equal(81, compact.Models.Sum(row => row.SkillSupplyRecords));
        Assert.Equal(810, compact.Models.Sum(row => row.Usage!.InputTokens)); Assert.Equal(0.81m, compact.Models.Sum(row => row.Usage!.CostUsd));
        Assert.All(compact.Models, row => { Assert.Empty(row.Roles); Assert.Empty(row.SkillsSupplied); Assert.Empty(row.Usage!.RawMetadata); Assert.True(row.Usage.Source.Length <= 200); });
        Assert.Equal(18, Assert.Single(compact.Models, row => row.AttributionOmitted).Invocations);
        Assert.True(System.Text.Json.JsonSerializer.Serialize(compact).Length * 3 < System.Text.Json.JsonSerializer.Serialize(full).Length);
    }

    [Fact]
    public void Provider_native_tool_ids_are_scoped_to_each_invocation()
    {
        var session = new Session();
        foreach (var id in new[] { "first-run", "second-run" })
        {
            session.Runs.Add(new() { RunId = id, Agent = "A", Provider = "P", Model = "M" });
            RuntimeEvents.Append(session, new() { RunId = id, Agent = "A", NativeId = "call-1", Kind = RuntimeEventKind.ToolStarted });
        }
        Assert.Equal(2, Assert.Single(UsageLedger.Contributions(session).Models).ToolCalls);
    }

    [Theory]
    [InlineData("error", RunOutcome.Failed)]
    [InlineData("timeout", RunOutcome.TimedOut)]
    [InlineData("cancel", RunOutcome.Cancelled)]
    public async Task Gateway_preserves_reported_usage_when_later_transport_throws(string failure, RunOutcome outcome)
    {
        using var box = new Sandbox("gateway-partial-usage"); var memory = new MemoryStore(Path.Combine(box.Home, "usage.db"));
        var grant = MemoryGrant.User(memory.Project(box.Project).Id); using var cancellation = new CancellationTokenSource();
        var adapter = new UsageAdapter(box.Platform)
        {
            SecondFailure = failure == "error" ? new InvalidOperationException("Fixture transport failed") : new OperationCanceledException(),
            BeforeSecondFailure = failure == "cancel" ? cancellation.Cancel : null,
        };
        var result = await new AgentCapabilityGateway(new McpProbe(box.Platform, new ProcessRunner(box.Platform))).RunAsync(adapter,
            new() { Id = adapter.Id, Name = adapter.Name }, new() { Prompt = "Read then answer", WorkingDirectory = box.Project, MemoryTools = new(memory, grant, box.Project) }, cancellation.Token);
        Assert.Equal(outcome, result.Outcome); Assert.Equal(2, result.AdapterCalls.Count);
        Assert.Equal(10, result.Usage!.InputTokens); Assert.True(result.Usage.IsPartialAggregate);
        Assert.Null(result.AdapterCalls[1].Usage);
    }

    [Fact]
    public async Task Gateway_records_actual_calls_and_preserves_each_reported_model_without_shared_work_guessing()
    {
        using var box = new Sandbox("gateway-usage"); var memory = new MemoryStore(Path.Combine(box.Home, "usage.db"));
        var grant = MemoryGrant.User(memory.Project(box.Project).Id);
        var adapter = new UsageAdapter(box.Platform);
        var result = await new AgentCapabilityGateway(new McpProbe(box.Platform, new ProcessRunner(box.Platform))).RunAsync(adapter,
            new() { Id = adapter.Id, Name = adapter.Name }, new() { Prompt = "Read memory then answer", WorkingDirectory = box.Project, MemoryTools = new(memory, grant, box.Project) }, default);
        Assert.True(result.Success); Assert.Equal(2, result.AdapterCalls.Count); Assert.Equal(5, result.Duration.TotalSeconds);
        Assert.Equal("", result.ReportedModel); Assert.Equal(30, result.Usage!.InputTokens);
        var session = new Session();
        session.Runs.Add(new() { RunId = "gateway", Agent = "Router", Provider = "Fixture", Model = "auto", Usage = result.Usage, AdapterCalls = result.AdapterCalls.ToList() });
        RuntimeEvents.Append(session, new() { RunId = "gateway", Agent = "Router", Kind = RuntimeEventKind.ToolStarted, Title = "Shared gateway operation" });
        var snapshot = UsageLedger.Contributions(session);
        Assert.Equal(2, snapshot.Models.Sum(row => row.Invocations)); Assert.Equal(2, snapshot.Models.Count);
        Assert.All(snapshot.Models, row => { Assert.True(row.ModelReported); Assert.True(row.WorkAttributionPartial); Assert.Equal(0, row.ToolCalls); });
        Assert.Equal(10, snapshot.Models.Single(row => row.Model == "model-one").Usage!.InputTokens);
        Assert.Equal(20, snapshot.Models.Single(row => row.Model == "model-two").Usage!.InputTokens);
    }

    [Fact]
    public void Run_records_own_accounting_and_nested_provider_usage_is_not_added_again()
    {
        var session = new Session();
        session.Runs.Add(new() { RunId = "r1", Agent = "Coder", AgentId = "coder", Provider = "Provider", Model = "exact-model", TaskId = "task", Purpose = "Implement", Seconds = 2, Usage = new() { InputTokens = 100, OutputTokens = 10, CachedInputTokens = 20, ReasoningTokens = 3 } });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, RunId = "r1", ParentId = "r1", Agent = "Coder", Usage = new() { InputTokens = 100, OutputTokens = 10 } });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, RunId = "r1", ParentId = "r1/child", Agent = "Child", Usage = new() { InputTokens = 80, OutputTokens = 8 } });
        var result = UsageLedger.Contributions(session);
        var row = Assert.Single(result.Models);
        Assert.Equal("exact-model", row.Model); Assert.Equal(1, row.Invocations);
        Assert.Equal(110, row.ReportedTokens); Assert.Equal(100, row.Usage!.InputTokens);
        Assert.Equal(20, row.Usage.CachedInputTokens); Assert.Equal(3, row.Usage.ReasoningTokens);
        Assert.Contains("task", row.Tasks); Assert.Contains("Implement", row.Roles);
    }

    [Fact]
    public void Unknown_usage_and_duration_do_not_become_measured_zero()
    {
        var session = new Session();
        session.Runs.Add(new() { Agent = "Native", Provider = "Native CLI", Model = "Auto" });
        var row = Assert.Single(UsageLedger.Contributions(session).Models);
        Assert.Null(row.Usage); Assert.Null(row.ReportedTokens); Assert.Null(row.Seconds);
        Assert.Equal(1, row.UnreportedInvocations); Assert.Equal("Not reported", row.Coverage);
        session.Runs.Add(new() { Agent = "Native", Provider = "Native CLI", Model = "Auto", Usage = new() { InputTokens = 0, OutputTokens = 0 } });
        row = Assert.Single(UsageLedger.Contributions(session).Models);
        Assert.Equal(0, row.ReportedTokens); Assert.Equal("Partial provider report", row.Coverage);
    }

    [Fact]
    public void Same_agent_using_two_models_and_fallback_keeps_separate_contributions()
    {
        var session = new Session();
        session.Runs.Add(new() { RunId = "one", Agent = "Agent", Provider = "A", Model = "first", TaskId = "t", Outcome = "Failed", Usage = new() { InputTokens = 10, OutputTokens = 1 } });
        session.Runs.Add(new() { RunId = "two", Agent = "Agent", Provider = "B", Model = "second", TaskId = "t", Outcome = "Success" });
        session.RecoveryCheckpoints.Add(new() { TaskId = "t", FailedAgent = "Agent", NextAgent = "Agent" });
        RuntimeEvents.Append(session, new() { RunId = "two", Agent = "Agent", Kind = RuntimeEventKind.FileChanged, Path = "src/file.cs", Source = RuntimeEventSource.FileWatcher });
        RuntimeEvents.Append(session, new() { RunId = "two", Agent = "Agent", Kind = RuntimeEventKind.TestCompleted, Title = "dotnet test", ExitCode = 0 });
        RuntimeEvents.Append(session, new() { RunId = "two", Agent = "Agent", Kind = RuntimeEventKind.SkillUsed, Title = "Skill supplied: Review" });
        var result = UsageLedger.Contributions(session);
        Assert.Equal(2, result.Models.Count);
        var second = result.Models.Single(row => row.Model == "second");
        Assert.Single(second.Files); Assert.Single(second.Tests); Assert.Single(second.SkillsSupplied);
        Assert.Equal(1, result.Handoffs); Assert.Equal(1, result.Models.Single(row => row.Model == "first").Errors);
        Assert.Null(second.Usage); Assert.Equal(0, second.SkillsObserved);
    }

    [Fact]
    public void Project_history_never_includes_foreign_or_projectless_sessions_and_keeps_exact_models()
    {
        using var box = new Sandbox("usage-contribution"); var store = box.Core().Sessions;
        var own = new Session { Project = box.Root, Agents = ["Agent"] };
        own.Runs.Add(new() { Agent = "Agent", Provider = "P", Model = "retained-model", Usage = new() { InputTokens = 7, OutputTokens = 2 } }); store.Save(own);
        var foreign = new Session { Project = Path.Combine(box.Root, "foreign") };
        foreign.Runs.Add(new() { Agent = "Private", Model = "secret-model", Usage = new() { InputTokens = 999 } }); store.Save(foreign);
        store.Save(new Session { Project = box.Root, Projectless = true });
        var result = UsageLedger.ProjectContributions(store.List(), box.Root);
        Assert.Equal(1, result.Sessions); Assert.Equal("retained-model", Assert.Single(result.Models).Model);
        Assert.Equal(9, result.Models[0].ReportedTokens);
    }

    [Fact]
    public void Event_only_legacy_history_uses_last_root_envelope_per_run_and_never_child_tokens()
    {
        var session = new Session();
        foreach (var input in new long[] { 10, 20 }) RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, RunId = "run", ParentId = "run", Agent = "Agent", Provider = "P", Model = "M", Usage = new() { InputTokens = input, OutputTokens = 2 } });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, RunId = "run", ParentId = "run/child", Agent = "Child", Usage = new() { InputTokens = 500, OutputTokens = 50 } });
        var row = Assert.Single(UsageLedger.Contributions(session).Models);
        Assert.Equal(22, row.ReportedTokens); Assert.Equal(1, row.Invocations);
    }

    [Fact]
    public void Selected_task_excludes_other_task_usage_and_omitted_completed_runs_are_not_resurrected()
    {
        var session = new Session { DroppedRuns = 1 };
        session.Runs.Add(new() { RunId = "kept", TaskId = "chosen", Agent = "Agent", Usage = new() { InputTokens = 5, OutputTokens = 0 } });
        session.Runs.Add(new() { RunId = "other", TaskId = "other", Agent = "Agent", Usage = new() { InputTokens = 999, OutputTokens = 0 } });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "omitted", TaskId = "chosen", Agent = "Agent" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentCompleted, ParentId = "omitted", RunId = "omitted", TaskId = "chosen", Agent = "Agent" });
        var row = Assert.Single(UsageLedger.Contributions(session, "chosen").Models);
        Assert.Equal(1, row.Invocations); Assert.Equal(5, row.ReportedTokens); Assert.Equal("Partial provider report", row.Coverage);
    }

    private sealed class UsageAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        private int _calls;
        public Exception? SecondFailure { get; init; }
        public Action? BeforeSecondFailure { get; init; }
        public override string Id => "usage-fixture";
        public override string Name => "Usage fixture";
        public override string Provider => "Fixture";
        public override string Description => "Deterministic accounting fixture";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        public override string DataDestination(string? model) => "Local fixture";
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            _calls++;
            if (_calls == 2 && SecondFailure is not null) { BeforeSecondFailure?.Invoke(); throw SecondFailure; }
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok,
                Text = _calls == 1 ? "TREX_TOOL_CALL {\"server\":\"trex-memory\",\"tool\":\"memory.get_project_context\",\"arguments\":{}}" : "Done",
                ReportedModel = _calls == 1 ? "model-one" : "model-two", Usage = new() { InputTokens = _calls * 10, OutputTokens = 1 }, Duration = TimeSpan.FromSeconds(_calls + 1) });
        }
    }
}
