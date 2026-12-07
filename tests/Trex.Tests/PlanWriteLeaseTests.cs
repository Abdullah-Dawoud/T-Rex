using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

// Work order item 110: only Build requests took the project write lease, though Full Access gives a plan or chat call write access too.
public sealed class PlanWriteLeaseTests
{
    private static RequestEngine Engine(Sandbox box, RequestKind kind, bool fullAccess)
    {
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Plan the notes page", Members = [member], Leader = member,
            Intent = new(kind, NeededCapability.EditProject, "Fixture"),
            NativeWorkspaceAutonomy = () => fullAccess,
        }, core.Registry, new ScriptedHost());
    }

    [Fact]
    public async Task A_plan_that_can_write_waits_for_the_project_writer_in_another_window()
    {
        using var box = new Sandbox("plan-write-lease");
        var engine = Engine(box, RequestKind.Plan, fullAccess: true);
        Assert.True(engine.RequestCanWriteProject);
        using var build = ProjectWriteLease.TryAcquire(box.Project, "build-in-other-window", out _);
        Assert.NotNull(build);

        await engine.RunAsync(default);

        Assert.Contains(engine.Session.Events, item => item.NativeType == "project_write_conflict");
        Assert.Empty(box.FakeLog());
    }

    [Fact]
    public void Requests_that_cannot_write_do_not_take_the_lease()
    {
        using var box = new Sandbox("plan-read-only");
        Assert.False(Engine(box, RequestKind.Plan, fullAccess: false).RequestCanWriteProject);
        Assert.False(Engine(box, RequestKind.Chat, fullAccess: false).RequestCanWriteProject);
        Assert.True(Engine(box, RequestKind.Chat, fullAccess: true).RequestCanWriteProject);
        Assert.True(Engine(box, RequestKind.Build, fullAccess: false).RequestCanWriteProject);
    }
}
