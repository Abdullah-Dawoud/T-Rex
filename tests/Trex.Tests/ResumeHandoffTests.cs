using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Review item 2, the resume path. A resumed task receives the checkpoint of the attempt that was interrupted: its own words, the files it
/// may have written and the completed results. A task that already finished is not called again, and the user reads that the task continues
/// instead of starting over.
/// </summary>
public sealed class ResumeHandoffTests
{
    [Fact]
    public async Task A_resumed_task_continues_from_the_interrupted_attempt_and_the_finished_task_is_not_called_again()
    {
        using var box = new Sandbox("resume-handoff");
        var promptDir = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", promptDir);
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        var interrupted = new Session { Project = box.Project, Status = SessionStatus.Interrupted, Mode = "build", Request = "Write a.txt and b.txt" };
        interrupted.Tasks.Add(new() { Id = "done-1", Agent = member.Id, State = TaskState.Done, AffectedFiles = ["b.txt"],
            Objective = "Write b.txt", Result = "wrote b.txt" });
        interrupted.Tasks.Add(new() { Id = "pending", Agent = member.Id, State = TaskState.Cancelled, QueuedAtInterruption = true,
            AffectedFiles = ["a.txt"], Objective = "Write a.txt" });
        interrupted.RecoveryCheckpoints.Add(new() { TaskId = "pending", FailedAgent = member.Id, Reason = "The call was stopped.",
            FailedAttempt = "I had written the first half of a.txt", FileObservations = ["a.txt: missing"] });
        sessions.Save(interrupted);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = interrupted.Request, Members = [member], Leader = member, AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        }, core.Registry, new ScriptedHost(), sessions, session: sessions.Load(interrupted.Id));

        var session = await engine.RunAsync(default);

        // The finished task is retained and never dispatched again: one call, for the interrupted task only.
        Assert.Single(box.FakeLog());
        var prompt = string.Concat(Directory.GetFiles(promptDir).Select(File.ReadAllText));
        Assert.Contains("RECOVERY HANDOFF", prompt, StringComparison.Ordinal);
        Assert.Contains("I had written the first half of a.txt", prompt, StringComparison.Ordinal);
        Assert.Contains("a.txt: missing", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not repeat completed work blindly", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Write b.txt", prompt, StringComparison.Ordinal);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("continues from what the earlier attempt did instead of starting over", StringComparison.Ordinal));
        Assert.Equal(TaskState.Done, Assert.Single(session.Tasks, task => task.Id == "done-1").State);
    }

    [Fact]
    public async Task A_resumed_task_without_a_checkpoint_still_starts_from_the_saved_work()
    {
        using var box = new Sandbox("resume-no-checkpoint");
        var promptDir = Path.Combine(box.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", promptDir);
        var core = box.Core();
        var member = Assert.Single(core.BuildMembers(null, agentIds: ["codex"]));
        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        var interrupted = new Session { Project = box.Project, Status = SessionStatus.Interrupted, Mode = "build", Request = "Write a.txt" };
        interrupted.Tasks.Add(new() { Id = "pending", Agent = member.Id, State = TaskState.Cancelled, QueuedAtInterruption = true,
            AffectedFiles = ["a.txt"], Objective = "Write a.txt" });
        sessions.Save(interrupted);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = interrupted.Request, Members = [member], Leader = member, AskBeforeWrites = false,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
        }, core.Registry, new ScriptedHost(), sessions, session: sessions.Load(interrupted.Id));

        var session = await engine.RunAsync(default);

        // No checkpoint, no invented handoff: the task runs once with its ordinary prompt and no line claims it continued something.
        Assert.Single(box.FakeLog());
        var prompt = string.Concat(Directory.GetFiles(promptDir).Select(File.ReadAllText));
        Assert.DoesNotContain("RECOVERY HANDOFF", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("continues from what the earlier attempt did", StringComparison.Ordinal));
    }
}
