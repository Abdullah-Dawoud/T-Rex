using Trex.Core.Agents;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexMemoryHandoffJourneyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(100)]
    [InlineData(2050)]
    [InlineData(5436)]
    public void Ollama_budget_accounts_for_dense_and_multibyte_text(int size)
    {
        using var box = new Sandbox("ollama-budget");
        var member = new TeamMember(new FixtureAdapter("ollama", box.Platform, ""), "qwen2.5:7b", null, false, PrivacyKind.Local);
        var ascii = RequestEngine.EstimatePromptTokens(member, new string('x', size));
        Assert.True(ascii > size / 3d);
        Assert.True(RequestEngine.EstimatePromptTokens(member, new string('界', size)) > ascii);
        if (size == 5436) Assert.True(ascii + 256 >= 2624);
    }

    [Fact]
    public async Task Agent_window_drops_optional_memory_before_touching_the_original_request()
    {
        using var box = new Sandbox("memory-agent-window");
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        for (var i = 0; i < 12; i++)
            store.Record(grant, new() { Content = $"retry note {i}: " + new string('q', 90), Source = new("user", $"note-{i}", "Fixture") });
        const string request = "Explain retry. Preserve this exact string: --flag=KeepCase";
        var adapter = new FixtureAdapter("Context tester", box.Platform, "Reviewed");
        var baseMember = new TeamMember(adapter, null, null, false, PrivacyKind.Local);
        var noMemory = await Run(baseMember, null);
        var baseLength = Assert.Single(noMemory.Dispatches).PromptCharacters;
        var full = await Run(baseMember, grant);
        Assert.True(adapter.Prompt.Length > baseLength + 1200);
        var window = (baseLength + 850) / 3 + 256 + 128;
        var member = baseMember with { ReportedContextWindow = window, ReportedMaxOutputTokens = 256 };
        var bounded = await Run(member, grant);
        var call = Assert.Single(bounded.Dispatches);
        Assert.Contains(request, adapter.Prompt);
        Assert.Equal(adapter.Prompt.Length, call.PromptCharacters);
        Assert.Equal(RequestEngine.EstimatePromptTokens(member, adapter.Prompt), call.EstimatedPromptTokens);
        Assert.True(call.EstimatedPromptTokens + call.EstimatedProviderOverheadTokens <= window - 256);
        Assert.True(call.ContextPreparationMilliseconds >= 0);
        Assert.True(Assert.Single(bounded.MemoryUses).Context.Text.Length < Assert.Single(full.MemoryUses).Context.Text.Length);

        async Task<Session> Run(TeamMember who, MemoryGrant? scope)
        {
            var engine = new RequestEngine(new() { Project = box.Project, Request = request, Members = [who], Leader = who,
                MemoryStore = scope is null ? null : store, MemoryGrant = scope, Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Deterministic local fixture") },
                new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
            return await engine.RunAsync(default);
        }
    }

    [Fact]
    public async Task Two_session_cross_agent_handoff_retains_exact_supplied_context_and_rejects_changed_source()
    {
        using var box = new Sandbox("memory-handoff-journey");
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        File.WriteAllText(Path.Combine(box.Project, "retry.txt"), "retry=2");
        var fact = store.Record(grant, new() { Content = "retry legacy eight attempts", Kind = MemoryKind.Workflow,
            Source = new("file", "retry.txt", "Retry source", MemoryHashes.FileHash(box.Project, "retry.txt")) });
        store.Verify(grant, fact.Id, box.Project);
        var first = new FixtureAdapter("Agent A", box.Platform, "Decision: retry requires current source inspection");
        var a = await Run(first, grant, "Explain retry");
        Assert.NotEmpty(store.Activities(grant, "retry"));
        store.RecordActivity(grant with { ReadImports = true }, new() { Agent = "Restricted import agent", Task = "retry source inspection", Result = "PRIVATE IMPORT CLAIM", SessionId = "restricted-session" });
        for (var i = 0; i < 30; i++) store.RecordActivity(grant, new() { Agent = "Distractor", Task = "unrelated image resizing " + i, Result = "UNRELATED IMAGE NOTE", SessionId = "other-" + i });
        File.WriteAllText(Path.Combine(box.Project, "retry.txt"), "retry=3");
        var second = new FixtureAdapter("Agent B", box.Platform, "Review pending: inspect retry.txt and run checks");
        var b = await Run(second, grant with { WriteProject = false }, "Continue retry source inspection");
        var context = Assert.Single(b.MemoryUses).Context;
        Assert.Contains("Agent A", second.Prompt);
        Assert.DoesNotContain("PRIVATE IMPORT CLAIM", second.Prompt);
        Assert.DoesNotContain("UNRELATED IMAGE NOTE", context.Text);
        Assert.DoesNotContain("retry legacy eight attempts", context.Text);
        Assert.Contains(context.Evidence, evidence => evidence.Id == fact.Id && evidence.State == "source-changed");
        Assert.Contains("T-Rex working handoff", context.Text);
        Assert.Contains(context.Evidence, evidence => evidence.Category == "Working handoff" && evidence.Source == b.Id);
        Assert.Contains(context.Text, second.Prompt);
        Assert.True(context.Submitted);
        Assert.True(context.Text.Length <= 12002);
        Assert.Equal((int)Math.Ceiling(context.Text.Length / 4.0), context.EstimatedTokens);
        var foreign = new MemoryGrant(store.Project(Path.Combine(box.Root, "foreign")).Id, true, true);
        var isolated = new FixtureAdapter("Agent C", box.Platform, "No cross-project context");
        await Run(isolated, foreign, "Continue retry source inspection");
        Assert.DoesNotContain("Agent A", isolated.Prompt);
        Assert.DoesNotContain("retry legacy eight attempts", isolated.Prompt);
        Assert.NotEqual(a.Id, b.Id);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            fixture = "Two RequestEngines, different simulated local adapters, real store/capture/source hashing; no live model",
            first_session = a.Id, receiving_session = b.Id, receiving_context_characters = context.Text.Length,
            estimated_tokens = context.EstimatedTokens, source_verification_reads = context.SourceVerificationReads,
            selected_memory_records = context.Items.Count, selected_evidence_entries = context.Evidence.Count,
            changed_source_claims_supplied = context.Text.Contains("retry legacy eight attempts") ? 1 : 0,
            previous_agent_evidence_selected = context.Evidence.Count(item => item.Category == "Agent activity"),
            note = "Context overhead and evidence selection only; no measured cognitive or productivity benefit."
        }));

        async Task<Session> Run(FixtureAdapter adapter, MemoryGrant scope, string request)
        {
            var member = new TeamMember(adapter, null, null, false, PrivacyKind.Local);
            var root = scope.ProjectId == grant.ProjectId ? box.Project : Path.Combine(box.Root, "foreign");
            Directory.CreateDirectory(root);
            var engine = new RequestEngine(new() { Project = root, Request = request, Members = [member], Leader = member,
                MemoryStore = store, MemoryGrant = scope, Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Deterministic local fixture") },
                new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
            return await engine.RunAsync(default);
        }
    }

    // Simulates only adapter replies. Retrieval, permissions, source hashing, capture and dispatch are real.
    private sealed class FixtureAdapter(string name, IPlatformService platform, string reply) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public string Prompt { get; private set; } = "";
        public override string Id => name; public override string Name => name; public override string Provider => "Local simulated adapter";
        public override string Description => "Deterministic memory journey";
        // Declared adapter data (the engine no longer branches on the agent id): this fixture declares what the Ollama adapter declares.
        public override double CharsPerToken => name == "ollama" ? 2.2 : 3.0;
        public override int PromptOverheadTokens => name == "ollama" ? 256 : 128;
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override AgentDetection Detect(IPlatformService service) => new() { Id = name, Name = name, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "Local simulated adapter";
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken token)
        { Prompt = invocation.Prompt; return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = reply }); }
    }
}
