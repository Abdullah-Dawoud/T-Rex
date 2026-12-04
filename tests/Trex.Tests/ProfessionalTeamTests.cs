using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Teams;
using Xunit;

namespace Trex.Tests;

public sealed class ProfessionalTeamTests
{
    [Theory]
    [InlineData("Use Blender as the main production environment. Create the complete production Python script.", false)]
    [InlineData("Use Blender as the main production environment, then promote the API to production.", true)]
    [InlineData("Update the production database.", true)]
    [InlineData("Change authentication in the Blender integration.", true)]
    public void Sensitive_department_gate_distinguishes_creative_production_from_live_systems(string description, bool expected)
    {
        var team = JobTeamCatalog.All[0];
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.EditProject, "Fixture");
        Assert.Equal(expected, DepartmentExecution.Resolve(team, intent, ["src/fixture.py"], taskDescription: description).RequiresFreshReview);
    }

    [Fact]
    public void Primary_catalog_preserves_legacy_selections_and_project_opt_out()
    {
        var settings = new TrexSettings { ActiveJobTeam = "security-review" };
        var project = new ProjectProfile { UseGeneralWork = true };
        var visible = DepartmentCustomization.Catalog(settings, project);
        Assert.Equal(12, visible.Count);
        var design = Assert.Single(visible, team => team.Id == "graphic-design-photo");
        Assert.Contains(design.Requirements, requirement => requirement.Id == "comfyui" && requirement.Level == RequirementLevel.Optional);
        Assert.Contains(visible, team => team.Id == "architecture-visualization");
        Assert.Contains(visible, team => team.Id == "engineering-cad");
        Assert.Contains(visible, team => team.Id == "security-review");
        Assert.Null(DepartmentCustomization.Resolve(settings, project));
        Assert.Equal("security-review", DepartmentCustomization.Resolve(settings)!.Id);
        Assert.Equal("graphic-design-photo", DepartmentCustomization.Resolve(settings, new ProjectProfile { Department = "graphic-design-photo" })!.Id);
        var composed = DepartmentCustomization.Compose(visible.Take(3).ToArray(), "Studio");
        Assert.Equal("Studio", composed.Name);
        Assert.Equal(composed.Roles.Count, composed.Roles.Select(role => role.Id).Distinct().Count());
        Assert.Contains(visible[1].MemoryProfile.Priorities.First(), composed.MemoryProfile.Priorities);
    }

    [Fact]
    public void Departments_are_distinct_operational_contracts()
    {
        Assert.Equal(22, JobTeamCatalog.All.Count);
        Assert.Equal("Software Engineering", JobTeamCatalog.Get("software-builder")!.Name);
        Assert.NotNull(JobTeamCatalog.Get("ui-ux-design"));
        foreach (var team in JobTeamCatalog.All)
        {
            Assert.True(team.Roles.Count >= 3);
            Assert.NotEmpty(team.QualityGates);
            Assert.NotEmpty(team.MemoryProfile.Priorities);
            Assert.Contains(team.QualityGates, gate => gate.Required);
        }
        Assert.Equal(JobTeamCatalog.All.Count, JobTeamCatalog.All.Select(team => team.MemoryProfile.Id).Distinct().Count());
        Assert.Contains(JobTeamCatalog.Get("technical-product-animation")!.Requirements, item => item.Id == "blender");
    }

    [Fact]
    public void Expired_passive_refresh_reports_unknown_without_false_readiness()
    {
        using var box = new Sandbox();
        var core = new TrexCore(Trex.Core.Platform.PlatformFactory.Create(box.Home));
        var statuses = core.Teams.Check(JobTeamCatalog.All[0], TimeSpan.Zero);
        Assert.NotEmpty(statuses);
        Assert.All(statuses, status => Assert.Equal(RequirementState.NeedsCheck, status.State));
    }

    [Fact]
    public void Activation_is_proportional_and_uncertain_writes_are_conservative()
    {
        var team = JobTeamCatalog.Get("software-builder")!;
        var direct = DepartmentExecution.Resolve(team, new(RequestKind.Question, NeededCapability.ReadProject, "question"));
        Assert.Equal(ExecutionShape.Direct, direct.Shape);
        Assert.Single(direct.Roles);
        var planned = DepartmentExecution.Resolve(team, new(RequestKind.Build, NeededCapability.EditProject, "feature"));
        Assert.Equal(ExecutionShape.Planned, planned.Shape);
        Assert.True(planned.Roles.Count >= 3);
        var sensitive = DepartmentExecution.Resolve(team, new(RequestKind.Build, NeededCapability.EditProject, "change"), ["src/Auth/Login.cs"]);
        Assert.Equal(ExecutionShape.Sensitive, sensitive.Shape);
        Assert.True(sensitive.RequiresFreshReview);
        var disabled = team with { Roles = team.Roles.Select(role => role with { Enabled = false }).ToArray() };
        Assert.True(DepartmentExecution.Resolve(disabled, new(RequestKind.Build, NeededCapability.Destructive, "delete")).RequiresFreshReview);
    }

    [Fact]
    public void Readiness_keeps_optional_failures_separate_and_denials_beat_probes()
    {
        var required = new TeamRequirement(RequirementKind.Skill, "tool", "Tool", RequirementLevel.Required, "task");
        var fact = new CapabilityObservation { Installed = true, Enabled = true, Compatible = true, PermissionGranted = false, ProbeSucceeded = false };
        Assert.Equal(CapabilityReadiness.NeedsPermission, CapabilityReadinessService.Evaluate(fact).State);
        var statuses = new[] { new RequirementStatus(required, RequirementState.Ready, "checked", null), new(required with { Level = RequirementLevel.Optional }, RequirementState.Missing, "absent", null) };
        Assert.Equal(TeamReadiness.Ready, CapabilityReadinessService.Aggregate(statuses));
        Assert.Equal(TeamReadiness.PartiallyReady, CapabilityReadinessService.Aggregate([statuses[0], statuses[1] with { Requirement = required with { Level = RequirementLevel.Recommended } }]));
        Assert.Equal(TeamReadiness.NeedsSetup, CapabilityReadinessService.Aggregate([new(required, RequirementState.NotOnThisSystem, "unsupported", null)]));
        Assert.Equal(1, JobTeamService.Progress([new(required, RequirementState.NotOnThisSystem, "unsupported", null)]).Total);
        Assert.Equal(CapabilityReadiness.NeedsCheck, CapabilityReadinessService.Evaluate(fact with { PermissionGranted = true, ProbeSucceeded = true, ObservedAt = DateTimeOffset.UtcNow.AddDays(-1) }).State);
    }

    [Fact]
    public void Customization_roundtrips_with_project_precedence_and_unknown_references()
    {
        using var sandbox = new Sandbox("professional-team");
        var settings = new TrexSettings();
        var custom = DepartmentCustomization.Duplicate(JobTeamCatalog.Get("software-builder")!, "My engineering");
        settings.CustomJobTeams.Add(custom);
        settings.DepartmentOverrides[custom.Id] = new() { Name = "Profile", AddedSkills = ["unknown-future-tool"] };
        var store = new SettingsStore(sandbox.Platform.Paths);
        store.Save(settings);
        var loaded = store.Load();
        var project = new ProjectProfile { Path = sandbox.Project, Department = custom.Id, DepartmentOverride = new() { Name = "Project" } };
        store.SaveProject(project);
        var resolved = DepartmentCustomization.Resolve(loaded, store.LoadProject(sandbox.Project));
        Assert.Equal("Project", resolved!.Name);
        Assert.Contains(resolved.Requirements, requirement => requirement.Id == "unknown-future-tool");
        Assert.Equal("software-builder", resolved.OriginId);
        Assert.NotEqual("software-builder", resolved.Id);
        Assert.Equal(8, TrexSettings.CurrentSchema); // additive professional team fields use a backed-up migration
    }

    [Fact]
    public void Stack_detection_is_bounded_parsed_and_never_auto_selects()
    {
        using var sandbox = new Sandbox("stack");
        File.WriteAllText(Path.Combine(sandbox.Project, "package.json"), "{\"dependencies\":{\"next\":\"1\",\"@supabase/supabase-js\":\"2\"}}");
        File.WriteAllText(Path.Combine(sandbox.Project, "readme-next.py.txt"), "react next supabase");
        using (var model = File.Create(Path.Combine(sandbox.Project, "drawing.ifc"))) model.SetLength(1024 * 1024);
        var evidence = ProjectRecommendations.Inspect(sandbox.Project);
        Assert.Contains(evidence, item => item.Stack == "Next.js");
        Assert.Contains(evidence, item => item.Stack == "Supabase");
        Assert.Contains(evidence, item => item.Stack == "BIM");
        Assert.DoesNotContain(evidence, item => item.Stack == "Python");
        Assert.InRange(ProjectRecommendations.Suggest(evidence).Count, 1, 3);
        File.WriteAllText(Path.Combine(sandbox.Project, "package.json"), "not valid json next");
        Assert.DoesNotContain(ProjectRecommendations.Inspect(sandbox.Project), item => item.Stack == "Next.js");
    }

    [Fact]
    public void Invalid_custom_record_preserves_other_settings_and_unknown_payload()
    {
        using var sandbox = new Sandbox("invalid-department");
        File.WriteAllText(sandbox.Platform.Paths.Settings, """{"schema_version":7,"leader":"antigravity","custom_job_teams":[{"id":"broken","name":"Broken","summary":"x","approval":"future_policy"}],"future_option":{"keep":true}}""");
        var store = new SettingsStore(sandbox.Platform.Paths);
        var settings = store.Load();
        Assert.Equal("antigravity", settings.Leader);
        Assert.Contains(store.LoadIssues, issue => issue.Contains("department", StringComparison.OrdinalIgnoreCase));
        store.Save(settings);
        var saved = File.ReadAllText(sandbox.Platform.Paths.Settings);
        Assert.Contains("future_policy", saved);
        Assert.Contains("future_option", saved);
    }

    [Fact]
    public async Task Department_question_uses_one_direct_agent_and_unavailable_pin_is_repairable()
    {
        using var sandbox = new Sandbox("department-direct");
        var core = sandbox.Core();
        core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "What is this project?", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Ask);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Single(session.Runs);
        Assert.Empty(session.Tasks);
        Assert.Contains(session.Timeline, item => item.Text.Contains("Department: Software Development. Direct"));
        core.Settings.DepartmentOverrides["software-builder"] = new() { AgentPins = new() { ["executor"] = "missing-agent" } };
        var error = Assert.Throws<InvalidOperationException>(() => core.CreateRequest(sandbox.Project, "What is this project?", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Ask));
        Assert.Contains("pinned agent/model", error.Message);
    }

    [Fact]
    public async Task Sensitive_file_change_cannot_complete_with_only_leader_claim()
    {
        using var sandbox = new Sandbox("department-sensitive");
        sandbox.LeaderPlans("""{"goal_status":"CONTINUE","reason":"Change auth.","tasks":[{"id":"a","title":"Write auth","objective":"Create auth/a.txt","executor":"Antigravity","dependencies":[],"affected_files":["auth/a.txt"]}]}""", """{"goal_status":"COMPLETE","reason":"Complete","verification":"Tests pass","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var host = new ScriptedHost();
        var engine = core.CreateRequest(sandbox.Project, "Create auth/a.txt", host, core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);
        var result = await engine.RunAsync(CancellationToken.None);
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, result.Status);
        Assert.Contains(result.Timeline, entry => entry.Text.Contains("Fresh sensitive review"));
        Assert.True(host.ApprovalRequests > 0);
    }

    [Fact]
    public async Task A_small_text_fix_is_planned_by_the_planner_not_routed_by_its_words()
    {
        // The word-based "isolated text task" shortcut is removed: the planner reads every request.
        using var sandbox = new Sandbox("department-small-fix");
        File.WriteAllText(Path.Combine(sandbox.Project, "a.txt"), "A small spelling typo.");
        var core = sandbox.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Fix the typo in a.txt", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);
        var result = await engine.RunAsync(CancellationToken.None);
        Assert.DoesNotContain(result.Timeline, entry => entry.Text.Contains("Direct isolated task"));
        Assert.Contains(sandbox.FakeLog(), line => line.Contains("|leader|"));
    }
}
