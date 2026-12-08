using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The wiring behind Continue, from a real plan rather than a hand-built session: what a run the person stopped actually ends as, and
/// whether the state a crash leaves can be continued. The rule is tested in ContinueRuleTests; this file tests what reaches it.
/// </summary>
public sealed class ContinueWiringTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private const string TaskMarker = "YOUR ASSIGNMENT:";
    private const string TwoTasks =
        """{"goal_status":"CONTINUE","reason":"Two tasks.","tasks":[{"id":"a","title":"First","objective":"First thing","executor":"solo","dependencies":[],"affected_files":[]},{"id":"b","title":"Second","objective":"Second thing","executor":"solo","dependencies":["a"],"affected_files":[]}]}""";

    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static RequestEngine Engine(Sandbox box, TeamMember solo) =>
        new(new()
        {
            Project = box.Project, Request = "Do the thing.", Leader = solo, Members = [solo],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1,
        }, new AgentRegistry(box.Platform, [solo.Adapter]), new ScriptedHost(ApprovalDecision.Allow));

    /// <summary>
    /// The person stops while the first task is running. The run ends Cancelled, the second task never ran, and the recovery list offers no
    /// Continue, because the rule does not treat a stop as continuable. That is existing behaviour, recorded as an open question in
    /// docs/decisions.md; this test is what keeps the claim measured rather than assumed.
    /// </summary>
    [Fact]
    public async Task A_run_the_person_stopped_ends_cancelled_with_unstarted_work_and_no_continue()
    {
        using var box = new Sandbox("continue-wiring-stop");
        using var cancel = new CancellationTokenSource();
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
        {
            if (invocation.Prompt.Contains(TaskMarker)) { cancel.Cancel(); return new() { Outcome = RunOutcome.Failed, Reason = "fixture: stopped" }; }
            return Ok(invocation.Prompt.Contains("TASK RESULTS:\n[{", StringComparison.Ordinal) ? Done : TwoTasks);
        });
        var session = await Engine(box, solo).RunAsync(cancel.Token).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.Equal(2, session.Tasks.Count);
        // The task that never ran is left cancelled, and the stop itself never marks it as work a crash left behind.
        Assert.Contains(session.Tasks, task => task.State == TaskState.Cancelled);
        Assert.DoesNotContain(session.Tasks, task => task.QueuedAtInterruption);
        Assert.NotNull(session.Outcome);
        Assert.DoesNotContain(session.Outcome!.Recovery, option => option.Kind == nameof(RecoveryKind.Continue));
        Assert.NotEmpty(session.Outcome.Recovery);
    }

    /// <summary>
    /// A crash instead of a stop, from the same real plan: the process dies while the first task runs, so nothing cleans up after it. The
    /// session is interrupted with its unstarted task still queued, and that is the state the desktop button and 'trex sessions continue'
    /// both read, so the rule has to say yes to it. This is the path the wiring has to work on.
    /// </summary>
    [Fact]
    public async Task A_crash_after_a_real_plan_leaves_a_state_continue_accepts()
    {
        using var box = new Sandbox("continue-wiring-crash");
        using var cancel = new CancellationTokenSource();
        var store = new SessionStore(box.Platform.Paths.Sessions);
        RequestEngine? engine = null;
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
        {
            if (invocation.Prompt.Contains(TaskMarker))
            {
                // The moment the process dies: the session is still marked running and its owner is gone.
                var live = engine!.Session;
                var ownerPid = live.OwnerPid;
                var ownerStarted = live.OwnerStarted;
                live.OwnerPid = 999_999;
                live.OwnerStarted = DateTimeOffset.UtcNow.AddDays(-1);
                store.Save(live);
                live.OwnerPid = ownerPid;
                live.OwnerStarted = ownerStarted;
                cancel.Cancel();
                return new() { Outcome = RunOutcome.Failed, Reason = "fixture: stopped" };
            }
            return Ok(invocation.Prompt.Contains("TASK RESULTS:\n[{", StringComparison.Ordinal) ? Done : TwoTasks);
        });
        engine = Engine(box, solo);
        var session = await engine.RunAsync(cancel.Token).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal([session.Id], store.MarkInterrupted());
        var reloaded = store.Load(session.Id)!;
        Assert.Equal(SessionStatus.Interrupted, reloaded.Status);
        // The task that never started is what makes continuing possible, and it is the crash that marks it.
        Assert.Contains(reloaded.Tasks, task => task.QueuedAtInterruption);
        Assert.True(RequestEngine.CanContinue(reloaded));
    }
}
