using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Trex.Core.Teams;
using Xunit;

namespace Trex.Tests;

public sealed class TrexPlannerTests
{
    [Fact]
    public void Intent_routing_prefers_edit_capability_over_name_and_quality_order()
    {
        using var box = new Sandbox("planner-edit");
        var reader = Member(box, "premium-editor", false, Capability.Planning, Capability.ReadFiles);
        var writer = Member(box, "ordinary", true, Capability.Planning, Capability.ReadFiles, Capability.WriteFiles);
        var router = new Router(new TrexSettings { QualityOrder = [reader.Id, writer.Id] });
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.EditProject, "Edit project");
        Assert.Same(writer, router.ChooseLeader([reader, writer], RoutingPreset.Automatic, "auto", intent));
        var decision = router.ExplainLeader([reader, writer], RoutingPreset.Automatic, "auto", intent);
        Assert.Contains(Capability.WriteFiles, decision.MatchedCapabilities);
        Assert.Empty(decision.MissingCapabilities);
        Assert.Contains("declared", decision.Explanation);
    }

    [Fact]
    public void Visual_requests_prefer_confirmed_image_models_and_reject_models_reported_blind()
    {
        using var box = new Sandbox("planner-vision");
        var textOnly = Member(box, "text-only", false, Capability.Planning, Capability.ReadFiles, Capability.Images);
        var vision = Member(box, "vision", false, Capability.Planning, Capability.ReadFiles, Capability.Images) with { VisionModel = true };
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.ImageInput | NeededCapability.ReadProject, "Inspect attached references") { RequiresVisualInput = true };
        var decision = new Router(new TrexSettings()).ExplainLeader([textOnly, vision], RoutingPreset.Automatic, "auto", intent);
        Assert.Same(vision, decision.Member);
        Assert.Contains(Capability.Images, decision.RequiredCapabilities);
        Assert.Empty(decision.MissingCapabilities);
        // Unknown model metadata with a working image transport is a labelled attempt, ranked below a confirmed model.
        var unverified = new Router(new TrexSettings()).ExplainLeader([textOnly], RoutingPreset.Automatic, "auto", intent);
        Assert.Same(textOnly, unverified.Member);
        Assert.DoesNotContain(Capability.Images, unverified.MissingCapabilities);
        // A model whose catalog reports no image input is never selected for visual work.
        var blocked = new Router(new TrexSettings()).ExplainLeader([textOnly with { VisionModel = false }], RoutingPreset.Automatic, "auto", intent);
        Assert.Contains(Capability.Images, blocked.MissingCapabilities);
    }

    [Fact]
    public void Permission_denied_writer_does_not_count_as_edit_capable()
    {
        using var box = new Sandbox("planner-permissions");
        var denied = Member(box, "denied", false, Capability.Planning, Capability.ReadFiles, Capability.WriteFiles);
        var allowed = Member(box, "allowed", true, Capability.Planning, Capability.ReadFiles, Capability.WriteFiles);
        var router = new Router(new TrexSettings { QualityOrder = [denied.Id, allowed.Id] });
        Assert.Same(allowed, router.ChooseLeader([denied, allowed], RoutingPreset.Automatic, "auto", new(RequestKind.Build, NeededCapability.EditProject, "Edit")));
    }

    [Theory]
    [InlineData(NeededCapability.RunShell, Capability.RunCommands, Capability.Testing)]
    [InlineData(NeededCapability.Browser, Capability.Browser, Capability.ReadFiles)]
    [InlineData(NeededCapability.ExternalNetwork, Capability.WebResearch, Capability.ReadFiles)]
    public void Tests_browser_and_research_use_declared_capabilities(NeededCapability needed, Capability required, Capability useful)
    {
        using var box = new Sandbox("planner-tools");
        var unrelated = Member(box, "best-expensive-name", false, Capability.Planning, Capability.ReadFiles);
        var capable = Member(box, "neutral", false, Capability.Planning, required, useful);
        var router = new Router(new TrexSettings { QualityOrder = [unrelated.Id, capable.Id] });
        Assert.Same(capable, router.ChooseLeader([unrelated, capable], RoutingPreset.BestQuality, "auto", new(RequestKind.Question, needed, "Check")));
    }

    [Fact]
    public void Configured_planner_remains_pinned_but_missing_capabilities_are_disclosed()
    {
        using var box = new Sandbox("planner-pin");
        var pinned = Member(box, "pinned", false, Capability.Planning);
        var writer = Member(box, "writer", true, Capability.Planning, Capability.WriteFiles, Capability.ReadFiles);
        var decision = new Router(new TrexSettings()).ExplainLeader([pinned, writer], RoutingPreset.Automatic, "pinned", new(RequestKind.Build, NeededCapability.EditProject, "Edit"));
        Assert.Same(pinned, decision.Member);
        Assert.Contains(Capability.WriteFiles, decision.MissingCapabilities);
        Assert.Contains("configured", decision.Explanation);
    }

    [Fact]
    public void Command_check_prefers_testing_capability_when_shell_support_is_equal()
    {
        using var box = new Sandbox("planner-testing");
        var shell = Member(box, "shell", false, Capability.Planning, Capability.RunCommands);
        var tester = Member(box, "tester", false, Capability.Planning, Capability.RunCommands, Capability.Testing);
        var router = new Router(new TrexSettings { QualityOrder = [shell.Id, tester.Id] });
        Assert.Same(tester, router.ChooseLeader([shell, tester], RoutingPreset.Automatic, "auto", new(RequestKind.Build, NeededCapability.RunShell, "Test")));
    }

    [Fact]
    public void Unrepresented_app_and_external_actions_require_separate_checks()
    {
        using var box = new Sandbox("planner-unassessed");
        var member = Member(box, "planner", false, Capability.Planning);
        var decision = new Router(new TrexSettings()).ExplainLeader([member], RoutingPreset.Automatic, "auto", new(RequestKind.Build, NeededCapability.AppControl | NeededCapability.ExternalCommunication, "Act"));
        Assert.True(decision.UnassessedNeeds.HasFlag(NeededCapability.AppControl));
        Assert.Contains("cannot assess", decision.Explanation);
    }

    [Fact]
    public void Local_only_filters_cloud_even_for_configured_pin_and_discloses_no_match()
    {
        using var box = new Sandbox("planner-local");
        var cloud = Member(box, "cloud", true, Capability.Planning, Capability.WriteFiles, Capability.ReadFiles);
        var local = Member(box, "local", false, Capability.Planning) with { Privacy = PrivacyKind.Local };
        var router = new Router(new TrexSettings());
        Assert.Same(local, router.ChooseLeader([cloud, local], RoutingPreset.LocalOnly, "cloud", new(RequestKind.Build, NeededCapability.EditProject, "Edit")));
        Assert.Null(router.ChooseLeader([cloud], RoutingPreset.LocalOnly, "cloud"));
        Assert.Null(router.ExplainLeader([cloud], RoutingPreset.LocalOnly, "cloud", new(RequestKind.Chat, NeededCapability.None, "Hello")).Member);
    }

    [Fact]
    public void Structured_build_plan_retains_roles_and_serializes_unknown_or_overlapping_writes()
    {
        var team = JobTeamCatalog.Get("software-builder")!;
        var plan = DepartmentExecution.Resolve(team, new(RequestKind.Build, NeededCapability.EditProject, "Feature"));
        Assert.Equal(RequestKind.Build, plan.Classification);
        Assert.True(plan.RequiredCapabilities.HasFlag(NeededCapability.EditProject));
        Assert.True(plan.RecommendedCapabilities.HasFlag(NeededCapability.RunShell));
        Assert.Equal(DepartmentParallelPolicy.Serial, plan.ParallelPolicy);
        Assert.True(plan.Roles.Count >= 4);
        Assert.NotEmpty(plan.ExpectedOutputs);
        Assert.Equal(plan.Gates, plan.CompletionGates);
        Assert.Contains("not additional agent calls", plan.Brief);
    }

    [Fact]
    public void Read_only_plan_allows_independent_inspection_and_sensitive_plan_requires_fresh_review()
    {
        var team = JobTeamCatalog.Get("research-lab")!;
        var read = DepartmentExecution.Resolve(team, new(RequestKind.Plan, NeededCapability.ExternalNetwork, "Research"));
        Assert.Equal(DepartmentParallelPolicy.IndependentReadOnly, read.ParallelPolicy);
        Assert.Equal(DepartmentRiskClassification.Routine, read.RiskClassification);
        var sensitive = DepartmentExecution.Resolve(team, new(RequestKind.Build, NeededCapability.EditProject, "Edit"), ["auth/login.cs"]);
        Assert.Equal(DepartmentParallelPolicy.Serial, sensitive.ParallelPolicy);
        Assert.Equal(DepartmentRiskClassification.Sensitive, sensitive.RiskClassification);
        Assert.True(sensitive.RequiresFreshReview);
        Assert.Contains(sensitive.CompletionGates, gate => gate.SensitiveOnly);
        var uncertain = DepartmentExecution.Resolve(team, new(RequestKind.Plan, NeededCapability.ReadProject, "Inspect"), riskUncertain: true);
        Assert.Equal(DepartmentRiskClassification.Uncertain, uncertain.RiskClassification);
    }

    private static TeamMember Member(Sandbox box, string id, bool canWrite, params Capability[] capabilities) =>
        new(new CapabilityAdapter(box.Platform, id, capabilities), null, null, canWrite, PrivacyKind.Cloud);

    private sealed class CapabilityAdapter(IPlatformService platform, string id, Capability[] capabilities) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture";
        public override string Description => "Declared capability fixture";
        public override IReadOnlySet<Capability> Capabilities { get; } = capabilities.ToHashSet();
        public override ImageTransportKind ImageTransport => Capabilities.Contains(Capability.Images) ? ImageTransportKind.NativeImageFlag : ImageTransportKind.None;
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Cloud;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Routing must not invoke an agent.");
    }
}
