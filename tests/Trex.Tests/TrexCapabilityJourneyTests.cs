using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Attachments;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexCapabilityJourneyTests
{
    [Fact]
    public async Task Offline_capability_journey_checks_real_tools_grants_handoff_and_bounded_recovery()
    {
        using var box = new Sandbox("capability-journey"); var core = box.Core();
        core.Settings.ActiveJobTeam = "software-builder";
        var measurements = new Dictionary<string, double>();
        var watch = Stopwatch.StartNew();
        var rows = CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>()), ["project.csproj"]);
        measurements["DiscoveryProjectionMs"] = watch.Elapsed.TotalMilliseconds;
        var discovered = Assert.Single(CapabilityHub.Filter(rows, "Software engineering workflow", "Discover", "Skills"));
        watch.Restart();
        for (var i = 0; i < 1000; i++) CapabilityHub.Filter(rows, "github", "Discover", "All types");
        measurements["CachedSearchMeanMs"] = watch.Elapsed.TotalMilliseconds / 1000;
        watch.Restart();
        var installed = await core.Skills.InstallAsync(discovered.Manifest!, null, null, default);
        measurements["OfflineInstallMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(PermissionChoice.AskEachTime, installed.PermissionChoices[SkillPermission.ReadFiles]);
        core.Skills.SetEnabled(installed.Id, false);
        watch.Restart();
        var setup = new SkillSetupService(core.Skills, core.Settings, () => core.SettingsStore.Save(core.Settings));
        var ready = await setup.ApplyAsync(installed.Id, "software-builder", true, true, null, default);
        measurements["EnableAttachRepairMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.True(ready.Attached); Assert.False(ready.PermittedWithoutApproval);
        core.Skills.SetPermission(installed.Id, SkillPermission.ReadFiles, PermissionChoice.AlwaysAllow); // explicit fixture approval
        watch.Restart();
        var active = core.Skills.ForRequest(null, [installed.Id]);
        var adapter = core.Registry.Get("codex")!;
        Assert.Single(core.Skills.ForProvider(active, adapter).Instructions);
        measurements["TaskSkillPreflightMs"] = watch.Elapsed.TotalMilliseconds;

        var server = core.Skills.AddMcpServer("Journey local tool", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>());
        var spec = core.Skills.SpecFor(server)!;
        watch.Restart();
        var handshake = await core.McpProbe.TestAsync(spec, default, TimeSpan.FromSeconds(15));
        measurements["LocalHandshakeToolListMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.True(handshake.Ok, handshake.Message); Assert.Contains("list_items", handshake.Tools);
        core.ConnectionChecks.RecordHandshake(new() { SkillId = server.Id, Agent = "fixture", Ok = handshake.Ok,
            Message = handshake.Message, Configuration = ConnectionTester.Configuration(server, spec) });
        watch.Restart();
        var toolCheck = await core.ConnectionTester.TestAsync(server.Id, "codex", default, TimeSpan.FromSeconds(15), confirmCall: ConnectionTestApproval.ListItems);
        measurements["FakeAdapterReadOnlyToolJourneyMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.True(toolCheck.Ok, toolCheck.Message); Assert.True(toolCheck.ToolSeen); Assert.Equal("list_items", toolCheck.Tool);
        watch.Restart();
        var dashboard = CapabilityHub.Build(core, core.Connections.Build(new Dictionary<string, string>()));
        measurements["DashboardReadinessMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.StartsWith("AI-tested", Assert.Single(dashboard, item => item.Id == server.Id).Status);

        var session = new Session { Request = "Continue source inspection", Team = "software-builder", Project = box.Project };
        session.Tasks.Add(new() { Id = "inspect", Agent = "A", Title = "Inspect source", State = TaskState.Done, Result = "Fixture findings; verify against source" });
        var projectId = core.Memory.Project(box.Project).Id;
        core.Memory.RecordActivity(new(projectId, true, true), new() { Agent = "A", Task = "source inspection", Result = "Fixture finding remains unverified", SessionId = session.Id });
        watch.Restart();
        var handoff = MemoryRoleContext.Handoff(session, new("Inspect current source", ["inspect"], ["verify"], []), grant: new(projectId, true));
        measurements["ScopedHandoffMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.Contains("owner A", handoff); Assert.Contains("verify", handoff); Assert.True(handoff.Length <= 6000);
        var other = core.Memory.Project(Path.Combine(box.Root, "other-project"));
        Assert.Empty(core.Memory.Activities(new(other.Id, true), "source inspection"));

        var limited = new LocalAdapter("limited", box.Platform, true); var continuation = new LocalAdapter("continuation", box.Platform, false);
        var a = new TeamMember(limited, "fixture", null, false, PrivacyKind.Local);
        var b = new TeamMember(continuation, "fixture", null, false, PrivacyKind.Local);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Inspect source", Members = [a, b], Leader = a,
            Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            Recovery = new() { Mode = RecoveryMode.Preapproved, Grants = [new() { Project = box.Project, Destination = RecoveryDestination.ForMember(b), Operations = [RecoveryOperation.ReadOnly] }] } },
            new AgentRegistry(box.Platform, [limited, continuation]), new ScriptedHost(ApprovalDecision.Deny), core.Sessions);
        watch.Restart(); var recovered = await engine.RunAsync(default);
        measurements["StructuredFixtureFailoverMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(SessionStatus.CompleteWithFallback, recovered.Status); Assert.Single(recovered.RecoveryCheckpoints);
        Assert.Contains("RECOVERY HANDOFF", continuation.LastPrompt);

        var text = Path.Combine(box.Project, "source.txt"); await File.WriteAllTextAsync(text, "Actual local preview content");
        watch.Restart(); var preview = await FilePreviewService.LoadAsync(text, default);
        measurements["TextPreviewRoutingMs"] = watch.Elapsed.TotalMilliseconds;
        Assert.True(preview.Supported); Assert.Contains("Actual local preview", preview.Text);
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Trex.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);
        var output = Path.Combine(repo.FullName, ".tmp", "trex-capability-journey-measurements.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Scenario = "Local isolated journey; synthetic adapters, real local MCP protocol/files/storage. No live account or paid API.",
            Measurements = measurements, Note = "Single-run elapsed timings include runtime/cache variation. No baseline speedup or production latency claim." }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class LocalAdapter(string id, IPlatformService platform, bool limited) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public string LastPrompt { get; private set; } = "";
        public override string Id => id; public override string Name => id; public override string Provider => "Local synthetic";
        public override string Description => "Deterministic fixture, no model";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override AgentDetection Detect(IPlatformService service) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "Local fixture";
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken token)
        {
            LastPrompt = invocation.Prompt;
            return Task.FromResult(limited ? new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "HTTP 429 fixture", Failure = AgentAvailability.HttpFailure(429, "rate_limit_exceeded") }
                : new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Fixture continuation retained source inspection; current verification remains required." });
        }
    }
}
