using Trex.Core.Orchestration;
using Trex.Core.Projects;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexProjectWriteLeaseTests
{
    [Fact]
    public async Task Write_conflict_preserves_interrupted_session_for_explicit_retry()
    {
        using var box = new Sandbox("resume-write-conflict");
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        var interrupted = new Session { Project = box.Project, Status = SessionStatus.Interrupted, Request = "Write notes.txt" };
        interrupted.Tasks.Add(new() { Id = "pending", Agent = member.Id, State = TaskState.Cancelled,
            QueuedAtInterruption = true, AffectedFiles = ["notes.txt"], Objective = "Write notes.txt" });
        sessions.Save(interrupted);
        using var owner = ProjectWriteLease.TryAcquire(box.Project, "other-session", out _);
        Assert.NotNull(owner);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = interrupted.Request, Members = [member], Leader = member,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        }, core.Registry, new ScriptedHost(), sessions, session: sessions.Load(interrupted.Id));
        await engine.RunAsync(default);
        var saved = sessions.Load(interrupted.Id)!;
        Assert.Equal(SessionStatus.Interrupted, saved.Status);
        Assert.True(Assert.Single(saved.Tasks).QueuedAtInterruption);
        Assert.Contains(engine.Session.Events, item => item.NativeType == "project_write_conflict");
        Assert.DoesNotContain(saved.Events, item => item.NativeType == "project_write_conflict");
        Assert.Empty(box.FakeLog());

        owner.Dispose();
        var reopenedStore = new SessionStore(box.Platform.Paths.Sessions);
        var reopenedCore = box.Core();
        var reopenedMember = Assert.Single(reopenedCore.BuildMembers(null, agentIds: ["codex"]));
        var options = new RequestOptions
        {
            Project = box.Project, Request = saved.Request, Members = [reopenedMember], Leader = reopenedMember,
            AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        };
        var resumed = new RequestEngine(options, reopenedCore.Registry, new ScriptedHost(), reopenedStore, session: reopenedStore.Load(saved.Id));
        await resumed.RunAsync(default);
        Assert.True(File.Exists(Path.Combine(box.Project, "notes.txt")));
        var finished = Assert.Single(reopenedStore.Load(saved.Id)!.Tasks);
        Assert.Equal(TaskState.Done, finished.State);
        Assert.Equal(1, finished.Attempts);
        Assert.False(finished.QueuedAtInterruption);
        var calls = box.FakeLog().Length;
        var staleWindow = new RequestEngine(options, reopenedCore.Registry, new ScriptedHost(), reopenedStore, session: saved);
        var current = await staleWindow.RunAsync(default);
        Assert.Equal(TaskState.Done, Assert.Single(current.Tasks).State);
        Assert.Equal(calls, box.FakeLog().Length);
    }

    [Fact]
    public void A_project_has_one_writer_and_a_stale_marker_does_not_block_reacquisition()
    {
        using var box = new Sandbox("project-write-lease");
        var other = Directory.CreateDirectory(Path.Combine(box.Root, "other")).FullName;
        using (var first = ProjectWriteLease.TryAcquire(box.Project, "first", out var problem))
        {
            Assert.True(first is not null, problem);
            using var differentProject = ProjectWriteLease.TryAcquire(other, "other", out problem);
            Assert.True(differentProject is not null, problem);
            Assert.Null(ProjectWriteLease.TryAcquire(box.Project + Path.DirectorySeparatorChar, "contender", out problem));
            Assert.Contains("ownership", problem);
            Assert.Empty(ProjectScanner.List(box.Project));
        }
        using var next = ProjectWriteLease.TryAcquire(box.Project, "next", out var retryProblem);
        Assert.True(next is not null, retryProblem);
    }
}
