using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// When the fallback chain is exhausted, or the user declines the switch, the request ends on a state the user can continue from:
/// the task keeps its checkpoint, the text it had already produced is carried into the continuation, and one Continue re-enters the
/// same session instead of asking for the request again.
/// </summary>
public sealed class ResumableFailureTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private const string TaskMarker = "YOUR ASSIGNMENT:";
    /// <summary>A token-shaped string built at run time, so no secret-looking literal is committed.</summary>
    private static readonly string SecretToken = "ghp_" + new string('a', 24);
    private static readonly string PartialWithSecret = "Half an answer, the key is " + SecretToken + " and the rest follows.";

    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static AgentRunResult Unavailable(string code, string partial = "") => new()
    {
        Outcome = RunOutcome.Failed, Reason = "fixture: " + code, PartialText = partial,
        Failure = new(AgentAvailabilityState.TemporarilyUnavailable, code), FallbackEligible = true,
    };

    private static string PlanFor(string executor) =>
        $$"""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Do it","objective":"Do the thing","executor":"{{executor}}","dependencies":[],"affected_files":[]}]}""";

    private static Func<AgentInvocation, AgentRunResult> Planner(string executor) => invocation =>
        invocation.Prompt.Contains(TaskMarker) ? Ok("""{"result":"done"}""")
        : invocation.Prompt.Contains("TASK RESULTS:\n[{", StringComparison.Ordinal) ? Ok(Done) : Ok(PlanFor(executor));

    private static RequestEngine Engine(Sandbox box, IReadOnlyList<TeamMember> members, TeamMember leader, IEngineHost host,
        Session? session = null, RecoveryMode mode = RecoveryMode.Preapproved, int handoffs = 3)
    {
        var registry = new AgentRegistry(box.Platform, members.Select(member => member.Adapter).ToList());
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Do the thing.", Leader = leader, Members = members,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            TransportRecoveryAttempts = 2, TransportRecoveryDelay = TimeSpan.FromMilliseconds(1),
            MaximumAutomaticHandoffs = handoffs, MaxAutoFallbacks = 2, Recovery = new() { Mode = mode },
        }, registry, host, new SessionStore(box.Platform.Paths.Sessions), session: session);
    }

    /// <summary>A team of one: it plans, its task fails, and no other agent exists to take the task over.</summary>
    private static Func<AgentInvocation, AgentRunResult> Solo(AgentRunResult taskResult) => invocation =>
        invocation.Prompt.Contains(TaskMarker) ? taskResult
        : invocation.Prompt.Contains("TASK RESULTS:\n[{", StringComparison.Ordinal) ? Ok(Done) : Ok(PlanFor("solo"));

    [Fact]
    public async Task An_exhausted_chain_keeps_the_task_resumable_and_offers_one_continue()
    {
        using var box = new Sandbox("resume-exhausted");
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: Solo(Unavailable("provider_unavailable", "Half an answer")));
        var session = await Engine(box, [solo], solo, new ScriptedHost()).RunAsync(default);

        Assert.Equal(SessionStatus.Failed, session.Status);
        var checkpoint = Assert.Single(session.RecoveryCheckpoints);
        Assert.True(checkpoint.Resumable);
        Assert.Equal("Half an answer", checkpoint.PartialResponse);
        Assert.True(RequestEngine.CanResumePlan(session));
        var task = Assert.Single(session.Tasks);
        Assert.Equal(TaskState.Failed, task.State);
        Assert.True(task.QueuedAtInterruption);
        // One line, naming the agent, the error code and what Continue does.
        var message = Assert.Single(session.Timeline, entry => entry.Text.Contains("Continue resumes this task", StringComparison.Ordinal));
        Assert.Contains("solo", message.Text, StringComparison.Ordinal);
        Assert.Contains("provider_unavailable", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("no other agent can take it over", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Continue_re_enters_with_the_checkpoint_text_and_not_the_original_prompt()
    {
        using var box = new Sandbox("resume-continue");
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: Solo(Unavailable("provider_unavailable", PartialWithSecret)));
        var first = await Engine(box, [solo], solo, new ScriptedHost()).RunAsync(default);
        var checkpoint = Assert.Single(first.RecoveryCheckpoints);
        Assert.True(checkpoint.Resumable);
        // The text is stored redacted, and the request keeps it even though a later call succeeded.
        Assert.DoesNotContain(SecretToken, checkpoint.PartialResponse, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", checkpoint.PartialResponse, StringComparison.Ordinal);
        Assert.Equal(checkpoint.PartialResponse, first.PartialResponse);

        var adapter = (FixtureAdapter)solo.Adapter;
        var dispatched = adapter.Invocations.Count;
        var resumed = await Engine(box, [solo], solo, new ScriptedHost(), session: first).RunAsync(default);

        var second = adapter.Invocations.Skip(dispatched).ToList();
        Assert.NotEmpty(second);
        var continuation = Assert.Single(second, invocation => invocation.Prompt.Contains("CONTINUATION FROM THE SAVED CHECKPOINT", StringComparison.Ordinal));
        Assert.Contains(checkpoint.PartialResponse, continuation.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretToken, continuation.Prompt, StringComparison.Ordinal);
        Assert.NotEqual(adapter.Invocations[0].Prompt, continuation.Prompt);
        // The continuation kept its own state and did not become a finished request.
        Assert.NotEqual(SessionStatus.Complete, resumed.Status);
        Assert.True(RequestEngine.CanResumePlan(resumed));
    }

    [Fact]
    public async Task A_declined_switch_is_offered_again_from_continue_and_costs_no_budget()
    {
        using var box = new Sandbox("resume-declined");
        var lead = FixtureAdapter.Member(box.Platform, "lead", true, run: Planner("worker"));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => Unavailable("provider_unavailable", "Half an answer"));
        var helper = FixtureAdapter.Member(box.Platform, "helper", true, run: _ => Ok("""{"result":"helper did it"}"""));
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var first = await Engine(box, [lead, worker, helper], lead, host, mode: RecoveryMode.AskBeforeSwitching, handoffs: 1).RunAsync(default);

        Assert.Contains("Switch to another agent?", host.ApprovalTitles);
        Assert.Equal(0, ((FixtureAdapter)helper.Adapter).Calls);
        var checkpoint = Assert.Single(first.RecoveryCheckpoints, item => item.TaskId.Length > 0);
        Assert.True(checkpoint.Resumable);
        Assert.NotEmpty(checkpoint.DeclinedNextAgent);
        var message = Assert.Single(first.Timeline, entry => entry.Text.Contains("You declined switching", StringComparison.Ordinal));
        Assert.Contains("Continue offers that switch again", message.Text, StringComparison.Ordinal);
        // The refusal was the user's answer, not the handoff limit: the budget is untouched.
        Assert.DoesNotContain(first.Timeline, entry => entry.Text.Contains("handoffs per destination is used", StringComparison.Ordinal));
        Assert.True(RequestEngine.CanResumePlan(first));

        var second = new ScriptedHost(ApprovalDecision.Deny);
        await Engine(box, [lead, worker, helper], lead, second, session: first, mode: RecoveryMode.AskBeforeSwitching, handoffs: 1).RunAsync(default);
        Assert.Contains("Switch to another agent?", second.ApprovalTitles);
    }
}
