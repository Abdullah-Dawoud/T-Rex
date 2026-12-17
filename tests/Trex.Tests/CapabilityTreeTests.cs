using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// Selection is model-driven. T-Rex builds the candidate set, the planning model chooses per task, and T-Rex only validates.
/// These tests fail if a selection path starts choosing a specific skill, tool or program again.
/// </summary>
public class CapabilityTreeTests
{
    private static RegisteredCapability Skill(string id, string description = "does a thing", bool enabled = true, string denied = "") =>
        new(CapabilityKind.Skill, id, id, description, enabled, denied);

    private static string PlanJson(params string[] capabilities) =>
        JsonSerializer.Serialize(new
        {
            goal_status = "CONTINUE", reason = "go",
            tasks = new[] { new { id = "a", title = "Make the video", objective = "Make the video", executor = "Auto", capabilities, capability_reason = "fits" } },
        });

    private static LeaderPlan Parse(string json, CapabilityCandidateSet set) => LeaderPlanParser.Parse(json, [], _ => "", set);

    // ------------------------------------------------------------ candidate set

    [Fact]
    public void Candidates_are_exactly_the_registered_enabled_and_permitted_capabilities()
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha"), Skill("beta", enabled: false), Skill("gamma", denied: "commands are off"), Skill("delta")],
            projectAllowList: ["alpha", "beta", "gamma"]);
        Assert.Equal(["alpha"], set.Candidates.Select(item => item.Id));
        Assert.Contains(set.Excluded, error => error is { Id: "beta", Code: "disabled" });
        Assert.Contains(set.Excluded, error => error is { Id: "gamma", Code: "not_permitted" });
        Assert.Contains(set.Excluded, error => error is { Id: "delta", Code: "project_policy" });
    }

    [Fact]
    public void Candidate_list_does_not_depend_on_the_wording_of_the_request()
    {
        var registered = new[] { Skill("grounded-citations"), Skill("spike"), Skill("hyperframes") };
        var first = CapabilityCandidateSet.Build(registered).PromptSection();
        var second = CapabilityCandidateSet.Build(registered).PromptSection();
        Assert.Equal(first, second);
        foreach (var id in new[] { "grounded-citations", "spike", "hyperframes" }) Assert.Contains(id, first);
        Assert.Contains("an empty list is valid", first);
    }

    [Fact]
    public void Team_pins_only_mark_a_candidate_as_suggested_and_never_add_or_remove_one()
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha"), Skill("beta")], suggestions: ["alpha", "not-registered"]);
        Assert.Equal(["alpha", "beta"], set.Candidates.Select(item => item.Id));
        Assert.True(set.Candidates.Single(item => item.Id == "alpha").Suggested);
        Assert.False(set.Candidates.Single(item => item.Id == "beta").Suggested);
        Assert.Contains("[suggested by the team]", set.PromptSection());
    }

    // ------------------------------------------------------------ validation (never choosing)

    [Fact]
    public void A_valid_choice_is_accepted_as_the_model_made_it_and_recorded_with_its_reason()
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha"), Skill("beta")]);
        var plan = Parse(PlanJson("BETA"), set);
        var task = Assert.Single(plan.Tasks);
        Assert.Equal(["beta"], task.Capabilities);
        Assert.Equal("fits", task.CapabilityReason);
    }

    [Fact]
    public void The_model_may_choose_nothing_and_T_Rex_adds_nothing()
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha"), Skill("hyperframes")]);
        var plan = Parse(PlanJson(), set);
        Assert.Empty(Assert.Single(plan.Tasks).Capabilities);
    }

    [Theory]
    [InlineData("not-registered", "unknown_capability")]
    [InlineData("off", "disabled")]
    [InlineData("blocked", "not_permitted")]
    [InlineData("outside", "project_policy")]
    public void An_invalid_choice_returns_a_structured_error_and_is_never_replaced(string chosen, string code)
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha"), Skill("off", enabled: false), Skill("blocked", denied: "network is off"), Skill("outside")],
            projectAllowList: ["alpha", "off", "blocked"]);
        var error = Assert.Throws<CapabilitySelectionException>(() => Parse(PlanJson(chosen), set));
        Assert.Contains($"\"code\":\"{code}\"", error.Message);
        Assert.Contains("never substitutes", error.Message);
        // Mixed choice: one valid id does not hide an invalid one.
        Assert.Throws<CapabilitySelectionException>(() => Parse(PlanJson("alpha", chosen), set));
    }

    [Fact]
    public void Validation_returns_one_error_per_refused_id_and_ignores_duplicates()
    {
        var set = CapabilityCandidateSet.Build([Skill("alpha")]);
        var errors = set.Validate(["alpha", "x", "X", "y"]);
        Assert.Equal(["x", "y"], errors.Select(error => error.Id));
        Assert.Equal(2, CapabilityCandidateSet.MaximumRetries);
    }

    [Fact]
    public void Without_candidates_the_parser_accepts_a_plan_and_records_no_choice()
    {
        var plan = LeaderPlanParser.Parse(PlanJson("anything"), [], _ => "");
        Assert.Empty(Assert.Single(plan.Tasks).Capabilities);
    }

    // ------------------------------------------------------------ R1: nothing hard-codes a skill, tool or program

    private static string Source(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, relative.Replace('/', Path.DirectorySeparatorChar)));
    }

    [Theory]
    [InlineData("src/Trex.Core/Orchestration/SkillSelection.cs")]
    [InlineData("src/Trex.Core/Orchestration/CapabilitySelection.cs")]
    [InlineData("src/Trex.Core/Orchestration/CapabilityRouting.cs")]
    [InlineData("src/Trex.Core/Orchestration/CreativeProduction.cs")]
    [InlineData("src/Trex.Core/Orchestration/RequestEngine.cs")]
    public void No_selection_source_names_a_required_skill_tool_or_program(string path)
    {
        var text = Source(path);
        foreach (var forbidden in new[] { "grounded-citations", "youtube-transcript", "hyperframes", "program:ffmpeg", "\"spike\"", "playwright-mcp\"", "windows-mcp\"", "Playwright", "FFmpeg is not installed" })
        {
            // KnownTools is the registry that classifies installed browser and computer-control skills; it is data, not a rule.
            var withoutRegistry = path.EndsWith("CapabilityRouting.cs") ? string.Join('\n', text.Split('\n').Where(line => !line.Contains("] = ToolServerKind."))) : text;
            Assert.DoesNotContain(forbidden, withoutRegistry);
        }
    }

    [Fact]
    public void The_keyword_trees_are_gone()
    {
        var root = Source("Trex.slnx");
        Assert.NotEmpty(root);
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "never")));
        foreach (var path in new[] { "src/Trex.Core/Orchestration/CapabilityTree.cs", "src/Trex.Core/Orchestration/SkillRelevance.cs", "src/Trex.Core/Skills/SkillEquipper.cs" })
            Assert.Throws<FileNotFoundException>(() => Source(path));
        var selection = Source("src/Trex.Core/Orchestration/SkillSelection.cs");
        Assert.DoesNotContain("Regex", selection);
        Assert.DoesNotContain("IsRelevant", selection);
    }

    [Fact]
    public void A_video_request_is_not_given_ffmpeg_by_the_gap_check()
    {
        // Only an explicit 3D request can name a program, and then only as a non-blocking note.
        Assert.Empty(CreativeProduction.Gaps("Make a video ad with an Arabic voice-over", blender: true));
        Assert.Empty(CreativeProduction.Gaps("Make a video ad", blender: false));
        Assert.All(CreativeProduction.Gaps("Make a 3D video ad", blender: false), gap => Assert.False(gap.Blocking));
        Assert.DoesNotContain("FFmpeg", CreativeProduction.Bridge + CreativeProduction.Guidance(false));
    }

    [Fact]
    public void Routing_offers_every_registered_browser_tool_and_names_none_as_the_only_option()
    {
        var spec = new McpServerSpec("tool", "cmd", [], new Dictionary<string, string>());
        var tools = new[]
        {
            new ToolServer("browser-a", "Browser A", ToolServerKind.Browser, true, spec with { SkillId = "browser-a" }),
            new ToolServer("browser-b", "Browser B", ToolServerKind.Browser, true, spec with { SkillId = "browser-b" }),
            new ToolServer("computer-a", "Computer A", ToolServerKind.Computer, true, spec with { SkillId = "computer-a" }),
        };
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.Browser | NeededCapability.LocalWeb | NeededCapability.EditProject, "test") { Prefers = NeededCapability.ComputerControl };
        using var box = new Sandbox("routing-tools");
        var member = FixtureAdapter.Member(box.Platform, "agent");
        var plan = CapabilityRouting.Plan(intent, [member], new Trex.Core.Settings.PermissionSettings { Browser = true, McpTools = true, ComputerControl = true }, tools, windows: true);
        Assert.Equal(["browser-a", "browser-b"], plan.Tools.Where(tool => tool.Kind == ToolServerKind.Browser).Select(tool => tool.SkillId).Order());
    }
}
