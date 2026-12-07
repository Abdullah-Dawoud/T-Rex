using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Work order item 79: under Auto, the teams combined for a request become the request's department, so their approval level, roles and
/// quality gates apply as they do for a team picked by hand.
/// </summary>
public sealed class AutoDepartmentTests
{
    [Fact]
    public async Task An_auto_team_is_the_request_department_with_its_gates_and_approval_level()
    {
        using var sandbox = new Sandbox("auto-department");
        sandbox.LeaderPlans("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Read the sources.","tasks":[]}""");
        var core = sandbox.Core();
        Assert.True(AutoTeams.IsActive(core.Settings, null));
        // The user made the research team read-only; Auto must keep that rule when it picks the team.
        core.Settings.DepartmentOverrides["research-lab"] = new() { Approval = ApprovalLevel.ReadOnly };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        const string request = "Research competitor pricing and fact-check the sources";
        Assert.Equal(["research-lab"], AutoTeams.Resolve(core.Settings, profile, request)!.Selection.TeamIds);

        var engine = core.CreateRequest(sandbox.Project, request, new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []);

        var department = Assert.IsType<JobTeam>(engine.Options.Department);
        Assert.Equal("research-lab", department.Id);
        Assert.All(engine.Options.Members, member => Assert.False(member.CanWrite));
        var run = Assert.IsType<DepartmentRun>(engine.Options.DepartmentRun);
        Assert.NotEmpty(run.Gates);
        var session = await engine.RunAsync(CancellationToken.None);
        var plan = Assert.Single(session.Events, item => item.Kind == RuntimeEventKind.PlanCreated);
        Assert.Contains("Required gates:", plan.Detail, StringComparison.Ordinal);
        Assert.Contains(session.Timeline, item => item.Text.StartsWith("Department: ", StringComparison.Ordinal));
    }
}
