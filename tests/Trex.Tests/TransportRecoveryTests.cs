using System.Security.Cryptography;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// A provider transport interruption is waited out on the same agent and the task continues from its checkpoint, so a dropped
/// connection never ends the work with a manual Retry. Each test drives a whole request through the engine; none of them touches
/// a network or a real provider.
/// </summary>
public sealed class TransportRecoveryTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private const string TaskMarker = "YOUR ASSIGNMENT:";
    private const string ReviewMarker = "TASK RESULTS:\n[{";

    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static AgentRunResult Transport(string code, string partial = "") => new()
    {
        Outcome = RunOutcome.Failed, Reason = "fixture: " + code, PartialText = partial,
        Failure = new(AgentAvailabilityState.Disconnected, code), FallbackEligible = true,
    };

    private static string PlanFor(string executor) =>
        $$"""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Do it","objective":"Do the thing","executor":"{{executor}}","dependencies":[],"affected_files":[]}]}""";

    /// <summary>A leader that plans once, then reviews the task results.</summary>
    private static Func<AgentInvocation, AgentRunResult> Planner(string executor) => invocation =>
        invocation.Prompt.Contains(TaskMarker) ? Ok("""{"result":"done"}""")
        : invocation.Prompt.Contains(ReviewMarker, StringComparison.Ordinal) ? Ok(Done) : Ok(PlanFor(executor));

    private static RequestEngine Engine(Sandbox box, IReadOnlyList<TeamMember> members, TeamMember leader, IEngineHost host,
        int attempts = 3, bool automaticRecovery = true, TimeSpan? window = null, Session? session = null, int handoffs = 3)
    {
        var registry = new AgentRegistry(box.Platform, members.Select(member => member.Adapter).ToList());
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Do the thing.", Leader = leader, Members = members,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            AutomaticRecovery = automaticRecovery, TransportRecoveryAttempts = attempts,
            TransportRecoveryDelay = TimeSpan.FromMilliseconds(1), TransportRecoveryWindow = window ?? TimeSpan.FromMinutes(5),
            MaximumAutomaticHandoffs = handoffs, MaxAutoFallbacks = 2,
            Recovery = new() { Mode = RecoveryMode.Preapproved },
        }, registry, host, new SessionStore(box.Platform.Paths.Sessions), session: session);
    }

    /// <summary>
    /// Every file in the project with its hash, leaving out the engine's own runtime folder (its write lease): two equal fingerprints
    /// mean no work file was created or changed.
    /// </summary>
    private static string Fingerprint(string folder) => string.Join("\n", Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Where(path => !Path.GetRelativePath(folder, path).Replace('\\', '/').StartsWith(".trex-runtime/", StringComparison.Ordinal))
        .OrderBy(path => path, StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(folder, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));

    [Fact]
    public async Task A_dropped_stream_is_waited_out_and_the_same_task_finishes()
    {
        using var box = new Sandbox("transport-reconnect");
        var workerCalls = 0;
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner("worker"));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => ++workerCalls == 1
            ? Transport("stream_interrupted") : Ok("""{"result":"finished the task"}"""));
        var engine = Engine(box, [lead, worker], lead, new ScriptedHost());
        var session = await engine.RunAsync(default);

        Assert.Equal(2, workerCalls);
        Assert.Equal(SessionStatus.Complete, session.Status);
        var reconnect = Assert.Single(session.Timeline, entry => entry.Kind == TimelineKind.Fallback && entry.Text.Contains("reconnecting", StringComparison.Ordinal));
        Assert.Contains("provider connection dropped", reconnect.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("explicit continuation", StringComparison.OrdinalIgnoreCase));
        // The failing call is not dispatched a second time unchanged: the retry is told what the first attempt already did.
        var invocations = ((FixtureAdapter)worker.Adapter).Invocations;
        Assert.Equal(2, invocations.Count);
        Assert.NotEqual(invocations[0].Prompt, invocations[1].Prompt);
        Assert.Contains("CONTINUATION FROM THE SAVED CHECKPOINT", invocations[1].Prompt, StringComparison.Ordinal);
        Assert.Single(session.RecoveryCheckpoints);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.Resumable);
        // One successful result reaches the user: the interrupted attempt is not reported as a second answer, and its text is not repeated.
        // The interrupted attempt is not reported as a second answer from the worker, and its text appears once.
        Assert.Single(session.Messages, message => message.Type == MessageType.Result && message.From == "worker");
        Assert.Single(session.Messages, message => message.Text.Contains("finished the task", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_provider_that_stays_down_leaves_a_partial_request_with_one_continue()
    {
        using var box = new Sandbox("transport-exhausted");
        var plan = """{"goal_status":"CONTINUE","reason":"Two tasks.","tasks":[{"id":"a","title":"First","objective":"Do the first thing","executor":"solo","dependencies":[],"affected_files":[]},{"id":"b","title":"Second","objective":"Do the second thing","executor":"solo","dependencies":["a"],"affected_files":[]}]}""";
        var secondAttempts = 0;
        AgentRunResult Second()
        {
            secondAttempts++;
            return Transport("dns_failure", "Half an answer");
        }
        // One member, so nothing else can take the second task over.
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
            invocation.Prompt.Contains(ReviewMarker, StringComparison.Ordinal) ? Ok(Done)
            : invocation.Prompt.Contains("Do the second thing", StringComparison.Ordinal) ? Second()
            : invocation.Prompt.Contains(TaskMarker) ? Ok("""{"result":"first done"}""")
            : Ok(plan));
        var before = Fingerprint(box.Project);
        var engine = Engine(box, [solo], solo, new ScriptedHost(), attempts: 2);
        var session = await engine.RunAsync(default);

        Assert.Equal(3, secondAttempts);
        Assert.Equal(SessionStatus.Partial, session.Status);
        Assert.True(RequestEngine.CanResumePlan(session));
        var checkpoint = Assert.Single(session.RecoveryCheckpoints, item => item.Resumable);
        Assert.True(checkpoint.TaskId.Length > 0);
        Assert.Equal("Half an answer", checkpoint.PartialResponse);
        Assert.Contains("Your network is down", Assert.Single(session.Timeline, entry => entry.Kind == TimelineKind.Fallback).Text, StringComparison.Ordinal);
        var exhausted = Assert.Single(session.Timeline, entry => entry.Text.Contains("Provider unreachable after", StringComparison.Ordinal));
        Assert.Contains("last error: dns_failure", exhausted.Text, StringComparison.Ordinal);
        Assert.Equal(before, Fingerprint(box.Project));
        Assert.Contains(session.Tasks, task => task.State == TaskState.Failed && task.QueuedAtInterruption);
    }

    [Fact]
    public async Task With_automatic_recovery_off_a_dropped_stream_stops_and_asks_as_before()
    {
        using var box = new Sandbox("transport-recovery-off");
        var calls = 0;
        AgentRunResult Fail()
        {
            calls++;
            return Transport("stream_interrupted");
        }
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
            invocation.Prompt.Contains(ReviewMarker, StringComparison.Ordinal) ? Ok(Done)
            : invocation.Prompt.Contains(TaskMarker) ? Fail() : Ok(PlanFor("solo")));
        var engine = Engine(box, [solo], solo, new ScriptedHost(), automaticRecovery: false);
        var session = await engine.RunAsync(default);

        Assert.Equal(1, calls);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("explicit continuation", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("reconnecting", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(SessionStatus.Failed, session.Status);
    }

    [Theory]
    [InlineData(AgentAvailabilityState.UsageExhausted, "usage_limit_reached")]
    [InlineData(AgentAvailabilityState.AuthenticationRequired, "sign_in_required")]
    [InlineData(AgentAvailabilityState.PermissionBlocked, "permission_denied")]
    [InlineData(AgentAvailabilityState.AdapterConfigurationError, "invalid_model")]
    public async Task A_failure_that_is_not_a_transport_interruption_never_enters_the_loop(AgentAvailabilityState state, string code)
    {
        using var box = new Sandbox("transport-bypass-" + code);
        var calls = 0;
        AgentRunResult Fail()
        {
            calls++;
            return new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "fixture: " + code, Failure = new(state, code), FallbackEligible = true };
        }
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
            invocation.Prompt.Contains(ReviewMarker, StringComparison.Ordinal) ? Ok(Done)
            : invocation.Prompt.Contains(TaskMarker) ? Fail() : Ok(PlanFor("solo")));
        var engine = Engine(box, [solo], solo, new ScriptedHost());
        var session = await engine.RunAsync(default);

        Assert.Equal(1, calls);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("reconnecting", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("Provider unreachable after", StringComparison.Ordinal));
        Assert.NotEqual(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task Cancelling_during_a_backoff_wait_ends_the_request_at_once()
    {
        using var box = new Sandbox("transport-cancel");
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner("worker"));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => Transport("stream_interrupted"));
        var registry = new AgentRegistry(box.Platform, [lead.Adapter, worker.Adapter]);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Do the thing.", Leader = lead, Members = [lead, worker],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            TransportRecoveryAttempts = 3, TransportRecoveryDelay = TimeSpan.FromSeconds(30),
            MaximumAutomaticHandoffs = 3, MaxAutoFallbacks = 2, Recovery = new() { Mode = RecoveryMode.Preapproved },
        }, registry, new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        using var cancel = new CancellationTokenSource();
        var run = engine.RunAsync(cancel.Token);
        // The first reconnect wait is 30 s, so the run is inside it when the token is cancelled.
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        var stopped = System.Diagnostics.Stopwatch.StartNew();
        await cancel.CancelAsync();
        var session = await run.WaitAsync(TimeSpan.FromSeconds(10));
        stopped.Stop();

        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.True(stopped.Elapsed < TimeSpan.FromSeconds(1), $"cancellation took {stopped.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public async Task The_retry_carries_the_text_already_produced_and_is_not_the_same_call_again()
    {
        // A call that dies mid-answer leaves half a reply. The retry must hand that text back to the agent instead of asking the
        // same question from nothing, which would either lose the answer or make the agent start over.
        using var box = new Sandbox("transport-partial-prompt");
        var prompts = new List<string>();
        var calls = 0;
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner("worker"));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: invocation =>
        {
            if (!invocation.Prompt.Contains(TaskMarker, StringComparison.Ordinal)) return Ok("""{"result":"done"}""");
            prompts.Add(invocation.Prompt);
            return ++calls == 1 ? Transport("stream_interrupted", "Half the answer") : Ok("""{"result":"finished"}""");
        });
        var engine = Engine(box, [lead, worker], lead, new ScriptedHost());
        await engine.RunAsync(default);

        Assert.Equal(2, prompts.Count);
        Assert.Contains("Half the answer", prompts[1], StringComparison.Ordinal);
        Assert.NotEqual(prompts[0], prompts[1]);
    }
}
