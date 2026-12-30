using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>The planning model chooses capabilities per task. T-Rex validates, asks again on an invalid choice, and never substitutes.</summary>
public sealed class ModelDrivenSelectionTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static string PlanWith(string capabilities) =>
        $$"""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Make the video","objective":"Make the video","executor":"worker","difficulty":"moderate","dependencies":[],"affected_files":[],"capabilities":{{capabilities}},"capability_reason":"model reason"}]}""";

    private static readonly SkillContext SkillA = new("skill-a", "Skill A", "Does the first thing", "folder-a", "A instructions");
    private static readonly SkillContext SkillB = new("skill-b", "Skill B", "Does the second thing", "folder-b", "B instructions");

    private sealed record Rig(Session Session, FixtureAdapter Leader, FixtureAdapter Worker, ScriptedHost Host);

    private static async Task<Rig> RunAsync(Sandbox box, Func<int, string> planForCall)
    {
        var planCalls = 0;
        var leaderMember = FixtureAdapter.Member(box.Platform, "leader", true, run: invocation =>
            invocation.Prompt.Contains("TASK RESULTS:\n[{") ? Ok(Done) : Ok(planForCall(planCalls++)));
        var workerMember = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => Ok("""{"result":"done"}"""));
        var host = new ScriptedHost();
        var candidates = CapabilityCandidateSet.Build([
            new(CapabilityKind.Skill, SkillA.Id, SkillA.Name, SkillA.Description),
            new(CapabilityKind.Skill, SkillB.Id, SkillB.Name, SkillB.Description)], suggestions: ["skill-b"]);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "Make a video about our product.", Leader = leaderMember, Members = [leaderMember, workerMember],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            CandidateCapabilities = candidates, CandidateSkills = [SkillA, SkillB],
        }, new AgentRegistry(box.Platform, [leaderMember.Adapter, workerMember.Adapter]), host, new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        return new(session, (FixtureAdapter)leaderMember.Adapter, (FixtureAdapter)workerMember.Adapter, host);
    }

    [Fact]
    public async Task The_planner_sees_every_candidate_with_its_description_and_nothing_is_forced_on_it()
    {
        using var box = new Sandbox("selection-prompt");
        var rig = await RunAsync(box, _ => PlanWith("[]"));
        var planning = rig.Leader.Invocations[0];
        Assert.Contains("T-REX LIBRARY (optional skills and connected tools", planning.Prompt);
        Assert.Contains("Per task, list in \"capabilities\" the ids that help", planning.Prompt);
        Assert.Contains("an empty list is valid", planning.Prompt);
        Assert.Contains("skill-a (skill): Does the first thing", planning.Prompt);
        Assert.Contains("skill-b (skill): Does the second thing [suggested by the team]", planning.Prompt);
        Assert.Contains("\"capabilities\"", planning.Prompt);
        Assert.Empty(planning.Skills);
        // A video request does not make any program or skill a requirement.
        foreach (var forbidden in new[] { "ffmpeg", "FFmpeg", "hyperframes", "must use" }) Assert.DoesNotContain(forbidden, planning.Prompt);
    }

    [Fact]
    public async Task A_valid_choice_supplies_exactly_the_chosen_skill_to_that_task_and_records_the_reason()
    {
        using var box = new Sandbox("selection-valid");
        var rig = await RunAsync(box, _ => PlanWith("""["skill-a"]"""));
        var task = Assert.Single(rig.Session.Tasks);
        Assert.Equal(["skill-a"], task.Capabilities);
        Assert.Equal("model reason", task.CapabilityReason);
        var assignment = Assert.Single(rig.Worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:"));
        Assert.Equal(["skill-a"], assignment.Skills.Where(skill => skill.Assigned).Select(skill => skill.Id));
        // The rest of the library stays open to the step, assigned to nobody.
        Assert.Contains(assignment.Skills, skill => skill.Id == "skill-b" && !skill.Assigned);
    }

    [Fact]
    public async Task Choosing_nothing_supplies_nothing_and_no_default_is_added()
    {
        using var box = new Sandbox("selection-empty");
        var rig = await RunAsync(box, _ => PlanWith("[]"));
        Assert.Empty(Assert.Single(rig.Session.Tasks).Capabilities);
        Assert.DoesNotContain(Assert.Single(rig.Worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:")).Skills, skill => skill.Assigned);
    }

    [Fact]
    public async Task An_invalid_choice_returns_a_structured_error_and_the_model_chooses_again()
    {
        using var box = new Sandbox("selection-retry");
        var rig = await RunAsync(box, call => call == 0 ? PlanWith("""["ghost-skill"]""") : PlanWith("""["skill-b"]"""));
        var repair = Assert.Single(rig.Leader.Invocations, invocation => invocation.Prompt.Contains("Your previous reply was invalid"));
        Assert.Contains("unknown_capability", repair.Prompt);
        Assert.Contains("ghost-skill", repair.Prompt);
        Assert.Equal(["skill-b"], Assert.Single(rig.Session.Tasks).Capabilities);
        Assert.Equal(["skill-b"], Assert.Single(rig.Worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:")).Skills.Where(skill => skill.Assigned).Select(skill => skill.Id));
    }

    [Fact]
    public async Task After_the_bounded_retries_the_work_goes_on_without_the_unknown_capability_and_none_is_substituted()
    {
        using var box = new Sandbox("selection-fail");
        var rig = await RunAsync(box, _ => PlanWith("""["ghost-skill"]"""));
        // One plan and two retries, then the task runs without the skill nobody has.
        Assert.Equal(1 + CapabilityCandidateSet.MaximumRetries, rig.Leader.Invocations.Count(invocation => invocation.Label is "planning" or "plan repair"));
        Assert.Empty(Assert.Single(rig.Worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:")).Skills.Where(skill => skill.Assigned));
        Assert.Contains(rig.Session.Timeline, entry => entry.Text.Contains("No capability was substituted"));
        Assert.Contains(rig.Session.Timeline, entry => entry.Text.Contains("unknown_capability"));
    }
}
