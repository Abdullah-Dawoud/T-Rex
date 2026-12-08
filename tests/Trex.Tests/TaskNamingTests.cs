using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// A sentence that points at a task row has to name it the way the row does. The desktop numbers a planned task
/// ("#2") and shows every other id as it is, so the engine's sentences use the same rule. The direct path, which runs
/// one task outside the plan, names its task "direct-1"; a sentence that calls it "#1" points at a row that is not there.
/// </summary>
public sealed class TaskNamingTests
{
    [Fact]
    public void A_task_outside_the_plan_is_named_the_way_its_row_is_named()
    {
        using var box = new Sandbox("task-naming-direct");
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        var session = new Session { Project = box.Project, Request = "Fix the isolated text", Mode = "build", Status = SessionStatus.Interrupted };
        session.Tasks.Add(new() { Id = "direct-1", Title = "Local model change", Agent = member.Id,
            State = TaskState.Failed, Error = "The provider stopped." });
        session.Tasks.Add(new() { Id = "direct-2", Title = "Second change", Agent = member.Id,
            State = TaskState.Queued, Dependencies = ["direct-1"] });
        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        sessions.Save(session);
        session = sessions.Load(session.Id);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = session.Request, Members = [member], Leader = member, AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        }, core.Registry, new ScriptedHost(), sessions, session: session);

        engine.PropagateDependencyFailures();

        // Both rows read "direct-1" and "direct-2", so the sentence that points at them uses those names.
        Assert.Contains(session.Timeline, entry => entry.Text == "direct-2 not started: direct-1 Local model change is failed: The provider stopped.");
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("#1", StringComparison.Ordinal)
            || entry.Text.Contains("#2", StringComparison.Ordinal));
    }

    [Fact]
    public void A_planned_task_keeps_the_number_its_row_shows()
    {
        using var box = new Sandbox("task-naming-planned");
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        var session = new Session { Project = box.Project, Request = "Fix two things", Mode = "build", Status = SessionStatus.Interrupted };
        session.Tasks.Add(new() { Id = "task-0002", Title = "Second step", Agent = member.Id,
            State = TaskState.Failed, Error = "The provider stopped." });
        session.Tasks.Add(new() { Id = "task-0003", Title = "Third step", Agent = member.Id,
            State = TaskState.Queued, Dependencies = ["task-0002"] });
        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        sessions.Save(session);
        session = sessions.Load(session.Id);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = session.Request, Members = [member], Leader = member, AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        }, core.Registry, new ScriptedHost(), sessions, session: session);

        engine.PropagateDependencyFailures();

        Assert.Contains(session.Timeline, entry => entry.Text == "#3 not started: #2 Second step is failed: The provider stopped.");
    }
}
