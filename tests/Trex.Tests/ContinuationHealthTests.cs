using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Continuation health: a recovery checkpoint must guard only work that is still unfinished. A checkpoint left behind by a task that has since
/// finished used to hold the whole session read-only, which left the remaining tasks with no way to continue at all.
/// </summary>
public sealed class ContinuationHealthTests
{
    [Fact]
    public void A_checkpoint_for_a_finished_task_does_not_block_resuming_the_rest_of_the_plan()
    {
        var session = new Session { Id = "continuation-finished", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Queued, AffectedFiles = ["b.txt"] });
        session.RecoveryCheckpoints.Add(new()
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required",
        });

        // The checkpoint was made for t1, which has since finished: what it was unsure about is the verified result now.
        Assert.False(RequestEngine.HoldsWrites(session, session.RecoveryCheckpoints[0]));
        Assert.Equal("t2", Assert.Single(RequestEngine.ResumableTasks(session)).Id);
        Assert.True(RequestEngine.CanResumePlan(session));
    }

    [Fact]
    public void A_checkpoint_for_unfinished_work_still_blocks_the_resume()
    {
        var session = new Session { Id = "continuation-unfinished", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Failed, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write a.txt again", State = TaskState.Queued, AffectedFiles = ["a.txt"] });
        session.RecoveryCheckpoints.Add(new() { TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true });

        Assert.True(RequestEngine.HoldsWrites(session, session.RecoveryCheckpoints[0]));
        // t2 writes a file the interrupted write may have touched, so it waits for the inspection.
        Assert.Empty(RequestEngine.ResumableTasks(session));
        Assert.False(RequestEngine.CanResumePlan(session));
    }

    [Fact]
    public void A_finished_task_resolves_only_its_own_checkpoint()
    {
        var session = new Session { Id = "continuation-resolve", Status = SessionStatus.Partial, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Failed });
        var resolved = new RecoveryCheckpoint
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required",
            NextAction = "Inspect the files before retrying.",
        };
        var outstanding = new RecoveryCheckpoint { TaskId = "t2", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: write inspection required" };
        session.RecoveryCheckpoints.AddRange([resolved, outstanding]);

        RequestEngine.ResolveCheckpoints(session, "t1");

        Assert.False(resolved.WriteInspectionRequired);
        Assert.Equal("Resolved: the task finished", resolved.State);
        Assert.Equal("", resolved.NextAction);
        // The unfinished task keeps its inspection: nothing about it was verified.
        Assert.True(outstanding.WriteInspectionRequired);
        Assert.True(outstanding.BlocksWrites);
    }

    [Fact]
    public void A_crash_checkpoint_for_a_task_that_later_finished_no_longer_holds_the_session_read_only()
    {
        // What SessionStore.MarkInterrupted writes when the app stops mid-write, and the task is then finished by a repair or a continuation.
        var session = new Session { Id = "continuation-crash", Status = SessionStatus.Failed, Mode = "build" };
        session.Tasks.Add(new() { Id = "t1", Title = "Write a.txt", State = TaskState.Done, AffectedFiles = ["a.txt"] });
        session.Tasks.Add(new() { Id = "t2", Title = "Write b.txt", State = TaskState.Blocked, BlockKind = "dependency", AffectedFiles = ["b.txt"] });
        session.RecoveryCheckpoints.Add(new()
        {
            TaskId = "t1", WriteInspectionRequired = true, StateRecorded = true, State = "Blocked: interrupted write",
            Reason = "T-Rex stopped before the task reported completion.",
        });

        Assert.True(RequestEngine.CanResumePlan(session));
        Assert.Equal("t2", Assert.Single(RequestEngine.ResumableTasks(session)).Id);
    }

    [Fact]
    public void The_tail_of_a_failed_attempt_is_redacted_bounded_and_marked_when_it_was_cut()
    {
        Assert.Equal("", RequestEngine.FailedAttemptText("   "));
        Assert.Equal("short reply", RequestEngine.FailedAttemptText("short reply"));

        var longText = new string('x', 900) + " END";
        var tail = RequestEngine.FailedAttemptText(longText);
        Assert.StartsWith("[earlier text cut; last 600 characters]", tail, StringComparison.Ordinal);
        Assert.EndsWith("END", tail, StringComparison.Ordinal);
        Assert.Equal(600, tail.Length - "[earlier text cut; last 600 characters] ".Length);

        // The same redaction as the rest of the checkpoint: a token never reaches the next agent's prompt.
        Assert.DoesNotContain("ghp_", RequestEngine.FailedAttemptText("wrote it with ghp_" + new string('a', 36)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_agent_that_takes_over_receives_what_the_failed_attempt_had_written()
    {
        using var box = new Sandbox("continuation-handoff-text");
        const string plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";
        var calls = 0;
        var first = new FixtureAdapter("first", box.Platform, (_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1
            ? new AgentRunResult { Outcome = RunOutcome.Ok, Text = plan }
            : new AgentRunResult
            {
                Outcome = RunOutcome.Failed, Reason = "The provider stopped mid-write.",
                Text = "I started a.txt and wrote the first half; the rest needs b.txt next.",
            }));
        var next = new FixtureAdapter("next", box.Platform, (invocation, _) =>
        {
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "a.txt"), "written");
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" });
        });
        var leader = new TeamMember(first, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader, new TeamMember(next, null, null, true, PrivacyKind.Local)], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1,
        }, new AgentRegistry(box.Platform, [first, next]), new ScriptedHost());

        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        var handoff = Assert.Single(next.Calls).Prompt;
        Assert.Contains("What the failed attempt had written", handoff, StringComparison.Ordinal);
        Assert.Contains("I started a.txt and wrote the first half", handoff, StringComparison.Ordinal);
        // The same text stays on the checkpoint, so a later resume carries it too.
        Assert.Contains(session.RecoveryCheckpoints, checkpoint => checkpoint.FailedAttempt.Contains("first half", StringComparison.Ordinal));
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Calls { get; } = [];
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
            { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.CodeReview };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { lock (Calls) Calls.Add(invocation); return reply(invocation, cancellationToken); }
    }
}
