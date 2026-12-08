using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 3: a final delivery is not one stall budget. A call that streams part of an answer and then goes quiet is stopped on the
/// delivery budget, keeps what it produced, and is finished by the same agent from that text. A call that reported nothing keeps the general
/// budget and is not retried, and a call that may have produced a side effect is never replayed.
/// </summary>
public sealed class DeliveryStallTests
{
    private static RequestEngine Engine(Sandbox box, FixtureAdapter adapter, TimeSpan stall, TimeSpan delivery)
    {
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "What does the fixture say?", Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture read-only"),
            Members = [member], Leader = member, AutomaticRecovery = true, StallLimit = stall, DeliveryStallLimit = delivery,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
    }

    [Fact]
    public async Task A_delivery_that_goes_quiet_after_output_stops_on_the_delivery_budget_and_the_retry_carries_the_text()
    {
        using var box = new Sandbox("delivery-stall-partial");
        var calls = 0;
        var adapter = new FixtureAdapter("first", box.Platform, async (invocation, token) =>
        {
            if (Interlocked.Increment(ref calls) > 1) return new() { Outcome = RunOutcome.Ok, Text = "The rest of the answer." };
            // Mid-sentence on purpose: a text that looks finished is delivered as it is (no re-ask), which is a different case.
            invocation.OnResponseText?.Invoke("Half of the answer");
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var started = DateTime.UtcNow;
        var session = await Engine(box, adapter, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        var elapsed = DateTime.UtcNow - started;

        // The delivery budget (3 s) stopped it, not the general one (1 s): the answer was still being written.
        Assert.True(elapsed >= TimeSpan.FromSeconds(2.5), $"stopped after {elapsed.TotalSeconds:0.0}s on the general stall budget");
        Assert.Equal(2, adapter.Calls.Count);
        var retry = adapter.Calls[1].Prompt;
        // Deliberate behaviour change, not a test bent to match a random edit: the re-ask now comes from the single delivery path
        // (DeliverAsync), which asks the agent to finish the answer from the text it already wrote instead of the older second path.
        Assert.Contains("FINISH THE ANSWER", retry, StringComparison.Ordinal);
        Assert.Contains("Half of the answer", retry, StringComparison.Ordinal);
        Assert.Contains("Continue from that text and return the whole answer; do not start over and do not repeat what is already written.", retry, StringComparison.Ordinal);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Single(session.Events, item => item.NativeType == "provider_stalled");
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Info && entry.Text.Contains("T-Rex asked it to finish the answer from the text it had already written.", StringComparison.Ordinal));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("explicit continuation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_delivery_that_reports_nothing_keeps_the_general_budget_and_is_not_retried()
    {
        using var box = new Sandbox("delivery-stall-silent");
        var adapter = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var started = DateTime.UtcNow;
        var session = await Engine(box, adapter, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        var elapsed = DateTime.UtcNow - started;

        // A call that never reported anything is stopped on the general budget, as before, and gets no second call.
        Assert.True(elapsed < TimeSpan.FromSeconds(3), $"stopped after {elapsed.TotalSeconds:0.0}s on the delivery budget");
        Assert.Single(adapter.Calls);
        // One warning per episode, however many times the monitor ticked before the limit.
        Assert.Single(session.Events, item => item.NativeType == "provider_stalled");
        var run = Assert.Single(session.Runs, item => item.AgentId == "first");
        Assert.Contains("and was stopped. Files already written are kept", run.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("finishes the answer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stalled_delivery_that_may_have_run_a_command_is_not_retried()
    {
        using var box = new Sandbox("delivery-stall-side-effect");
        var adapter = new FixtureAdapter("first", box.Platform, async (invocation, token) =>
        {
            invocation.OnResponseText?.Invoke("Half of the answer.");
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "npm run build")
                { EventKind = RuntimeEventKind.CommandStarted, Id = "command-1", Surface = AgentSurface.Terminal, Command = "npm run build" });
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await Engine(box, adapter, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        // A call that may have changed something is never replayed, even with the text it had already produced.
        Assert.Single(adapter.Calls);
        var run = Assert.Single(session.Runs, item => item.AgentId == "first");
        Assert.Equal("stalled", run.HostTermination);
        Assert.True(run.SideEffectsPossible);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("may have run", StringComparison.Ordinal));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("finishes the answer", StringComparison.Ordinal));
        Assert.NotEqual(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task A_finished_delivery_is_never_stopped_on_the_delivery_budget_alone()
    {
        using var box = new Sandbox("delivery-stall-finished");
        var adapter = new FixtureAdapter("first", box.Platform, async (invocation, _) =>
        {
            invocation.OnResponseText?.Invoke("A complete answer.");
            return new() { Outcome = RunOutcome.Ok, Text = "A complete answer." };
        });
        var session = await Engine(box, adapter, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Single(adapter.Calls);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.DoesNotContain(session.Events, item => item.NativeType == "provider_stalled");
        // The text the answer streamed is kept once the call succeeds; it is the answer, and the next call clears it.
        Assert.Equal("A complete answer.", session.PartialResponse);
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
