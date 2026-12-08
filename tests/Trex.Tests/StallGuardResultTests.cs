using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 45: the stall guard stops a call that stays silent. A call that still returns a real result as the guard fires keeps that
/// result. A stalled call that had started work (a command) is not offered to another agent, and the timeline says the work may have run.
/// The final delivery call has its own, longer budget, and one that goes quiet after it started answering is finished from its own text.
/// </summary>
public sealed class StallGuardResultTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";

    private static RequestEngine Engine(Sandbox box, FixtureAdapter first, FixtureAdapter next)
    {
        var leader = new TeamMember(first, null, null, true, PrivacyKind.Local);
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader, new TeamMember(next, null, null, true, PrivacyKind.Local)], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false, StallLimit = TimeSpan.FromSeconds(1),
        }, new AgentRegistry(box.Platform, [first, next]), new ScriptedHost());
    }

    [Fact]
    public async Task A_result_that_lands_as_the_stall_guard_fires_is_kept()
    {
        using var box = new Sandbox("stall-success");
        var calls = 0;
        var first = new FixtureAdapter("first", box.Platform, async (invocation, _) =>
        {
            if (++calls == 1) return new() { Outcome = RunOutcome.Ok, Text = Plan };
            // Silent for longer than the stall limit; the answer arrives after the guard fired (the stop is not observed).
            await Task.Delay(TimeSpan.FromSeconds(3));
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "a.txt"), "written");
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" };
        });
        var next = new FixtureAdapter("next", box.Platform, (_, _) => Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "must not take over" }));
        var session = await Engine(box, first, next).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Contains(session.Events, item => item.NativeType == "provider_stalled");
        var task = Assert.Single(session.Tasks, item => item.Title == "Write A");
        Assert.Contains(session.Runs, run => run.TaskId == task.Id && run.AgentId == "first" && run.Outcome == nameof(RunOutcome.Ok) && run.HostTermination != "stalled");
        Assert.DoesNotContain(next.Calls, call => call.Prompt.Contains("Write a.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_stalled_call_that_started_a_command_is_not_handed_on_and_the_timeline_says_it_may_have_run()
    {
        using var box = new Sandbox("stall-command");
        var calls = 0;
        var first = new FixtureAdapter("first", box.Platform, async (invocation, token) =>
        {
            if (++calls == 1) return new() { Outcome = RunOutcome.Ok, Text = Plan };
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "npm install")
                { EventKind = RuntimeEventKind.CommandStarted, Id = "command-1", Surface = AgentSurface.Terminal, Command = "npm install" });
            // The command never reports back; the call stays silent until the guard stops it.
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var next = new FixtureAdapter("next", box.Platform, (_, _) => Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "must not take over" }));
        var session = await Engine(box, first, next).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        var task = Assert.Single(session.Tasks, item => item.Title == "Write A");
        var run = Assert.Single(session.Runs, item => item.TaskId == task.Id && item.AgentId == "first");
        Assert.Equal("stalled", run.HostTermination);
        Assert.True(run.SideEffectsPossible);
        Assert.Contains("may have run", run.Reason, StringComparison.Ordinal);
        Assert.Contains(session.Timeline, entry => entry.TaskId == task.Id && entry.Text.Contains("may have run", StringComparison.Ordinal));
        Assert.DoesNotContain(next.Calls, call => call.Prompt.Contains("Write a.txt", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ the final delivery call

    private static RequestEngine DeliveryEngine(Sandbox box, FixtureAdapter only, TimeSpan stall, TimeSpan delivery, bool automaticRecovery = true, TimeSpan? completeQuiet = null)
    {
        var leader = new TeamMember(only, null, null, true, PrivacyKind.Local);
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "What does this project do?", Members = [leader], Leader = leader, ChosenMode = ChatMode.Ask,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = automaticRecovery,
            StallLimit = stall, DeliveryStallLimit = delivery, DeliveryCompleteQuietLimit = completeQuiet ?? TimeSpan.FromSeconds(90),
        }, new AgentRegistry(box.Platform, [only]), new ScriptedHost());
    }

    /// <summary>Writes part of an answer, then goes quiet; the re-asked call finishes it.</summary>
    private static Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> QuietAfterText(string text, string then) => async (invocation, token) =>
    {
        if (invocation.Prompt.Contains("FINISH THE ANSWER", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = then };
        invocation.OnResponseText?.Invoke(text);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        catch (OperationCanceledException) { }
        return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
    };

    [Fact]
    public async Task A_delivery_call_that_goes_quiet_after_it_started_answering_is_finished_on_the_delivery_budget()
    {
        using var box = new Sandbox("delivery-stall");
        var only = new FixtureAdapter("first", box.Platform, QuietAfterText("Half an answer about the project", "The whole answer."));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        clock.Stop();

        Assert.Equal(2, only.Calls.Count);
        Assert.Contains("Half an answer about the project", only.Calls[1].Prompt, StringComparison.Ordinal);
        Assert.Contains("FINISH THE ANSWER", only.Calls[1].Prompt, StringComparison.Ordinal);
        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(2.5), $"the general budget stopped the call after {clock.Elapsed.TotalSeconds:0.#}s");
        Assert.Contains(session.Events, item => item.NativeType == "provider_stalled");
        Assert.Contains(session.Messages, message => message.Text == "The whole answer.");
    }

    [Fact]
    public async Task A_delivery_call_that_never_reports_anything_keeps_the_general_stall_budget()
    {
        using var box = new Sandbox("delivery-silent");
        var stops = new List<TimeSpan>();
        var only = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            lock (stops) stops.Add(clock.Elapsed);
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotEmpty(stops);
        Assert.True(stops[0] < TimeSpan.FromSeconds(2.5), $"a silent call was given the delivery budget: {stops[0].TotalSeconds:0.#}s");
        Assert.DoesNotContain(only.Calls, call => call.Prompt.Contains("FINISH THE ANSWER", StringComparison.Ordinal));
        Assert.Equal("", session.PartialResponse);
    }

    [Fact]
    public async Task A_delivery_call_that_started_work_is_never_repeated()
    {
        using var box = new Sandbox("delivery-command");
        var only = new FixtureAdapter("first", box.Platform, async (invocation, token) =>
        {
            invocation.OnResponseText?.Invoke("Half an answer about the project");
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "npm test")
                { EventKind = RuntimeEventKind.CommandStarted, Id = "command-1", Surface = AgentSurface.Terminal, Command = "npm test" });
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Single(only.Calls);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Warning && entry.Text.Contains("may have run", StringComparison.Ordinal));
        Assert.Contains(session.Runs, run => run.HostTermination == "stalled" && run.SideEffectsPossible);
    }

    [Fact]
    public async Task Two_stalls_in_a_row_leave_one_warning_and_the_partial_answer()
    {
        using var box = new Sandbox("delivery-twice");
        var only = new FixtureAdapter("first", box.Platform, async (invocation, token) =>
        {
            invocation.OnResponseText?.Invoke("Half an answer about the project");
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, only.Calls.Count);
        Assert.Single(session.Timeline, entry => entry.Kind == TimelineKind.Warning && entry.Text.Contains("went silent", StringComparison.Ordinal));
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete, session.Status);
        Assert.Contains("Half an answer about the project", session.PartialResponse, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quiet_delivery_call_is_not_re_asked_when_automatic_recovery_is_off()
    {
        using var box = new Sandbox("delivery-manual");
        var only = new FixtureAdapter("first", box.Platform, QuietAfterText("Half an answer about the project", "The whole answer."));
        await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), automaticRecovery: false).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Single(only.Calls);
    }

    [Theory]
    [InlineData(ChatMode.Ask, "What does this project do?")]
    [InlineData(ChatMode.Auto, "hi")]
    public async Task A_delivery_call_is_re_asked_exactly_once_on_every_direct_route(ChatMode mode, string request)
    {
        using var box = new Sandbox("delivery-once");
        var only = new FixtureAdapter("first", box.Platform, QuietAfterText("Half an answer", "The whole answer."));
        var leader = new TeamMember(only, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = request, Members = [leader], Leader = leader, ChosenMode = mode,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = true,
            StallLimit = TimeSpan.FromSeconds(1), DeliveryStallLimit = TimeSpan.FromSeconds(3),
        }, new AgentRegistry(box.Platform, [only]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, only.Calls.Count);
        Assert.Single(session.Timeline, entry => entry.Text.Contains("went quiet while writing", StringComparison.Ordinal));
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

    [Fact]
    public async Task A_delivery_call_whose_answer_looks_finished_is_stopped_after_the_short_quiet_window()
    {
        // The program wrote a complete answer and then kept running. The answer is finished, so the call is stopped on the short quiet
        // window instead of the longer delivery budget, and the answer it already wrote is kept.
        using var box = new Sandbox("delivery-complete-quiet");
        var only = new FixtureAdapter("first", box.Platform, QuietAfterText("The answer is on disk.", "The answer is on disk."));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(12), completeQuiet: TimeSpan.FromSeconds(2))
            .RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"the call was stopped after {clock.Elapsed.TotalSeconds:0.#}s");
        // The answer was finished, so it is delivered as written and the call is not re-asked.
        Assert.Single(only.Calls);
        Assert.Contains(session.Messages, message => message.Text == "The answer is on disk.");
        Assert.Contains(session.Events, item => item.NativeType == "provider_stalled");
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("asked it to finish the answer", StringComparison.Ordinal));
        // The answer is complete, so the user is not told the work was stopped or left unfinished.
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("went silent", StringComparison.Ordinal));
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("delivered the answer as it was written", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_delivery_call_whose_answer_stops_mid_sentence_keeps_the_longer_budget()
    {
        // The text stops mid-sentence, so it is not treated as a finished answer: the call keeps the delivery budget, which gives a slow
        // model the time to finish instead of cutting it off.
        using var box = new Sandbox("delivery-open-quiet");
        var only = new FixtureAdapter("first", box.Platform, QuietAfterText("The answer is on disk and", "The answer is on disk."));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), completeQuiet: TimeSpan.FromSeconds(2))
            .RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));
        clock.Stop();

        Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(4), $"the call was stopped after {clock.Elapsed.TotalSeconds:0.#}s");
        Assert.Contains(session.Messages, message => message.Text == "The answer is on disk.");
    }

    [Fact]
    public void A_quiet_span_reads_in_the_unit_that_fits()
    {
        // The monitor ticks every few seconds, so the measured span is not a whole minute: the text says what was measured.
        Assert.Equal("1 second", RequestEngine.QuietSpan(TimeSpan.FromSeconds(1)));
        Assert.Equal("45 seconds", RequestEngine.QuietSpan(TimeSpan.FromSeconds(45)));
        Assert.Equal("1 minute", RequestEngine.QuietSpan(TimeSpan.FromMinutes(1)));
        Assert.Equal("1.5 minutes", RequestEngine.QuietSpan(TimeSpan.FromSeconds(90)));
    }

    [Fact]
    public async Task A_stopped_call_does_not_promise_a_faster_resume()
    {
        // Nothing changes the approach of the next call: the same prompt goes to the same agent. The text says what happened and no more.
        using var box = new Sandbox("stall-no-promise");
        var only = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        var reasons = string.Join("\n", session.Runs.Select(run => run.Reason));
        Assert.DoesNotContain("faster approach", reasons, StringComparison.Ordinal);
        Assert.Contains("files already written are kept", reasons, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_ordinary_failure_names_one_step_the_user_can_take()
    {
        // The checkpoint used to tell the user to continue "after destination, capability, privacy and invocation-budget authorization",
        // which is internal policy and nothing a person can do. It now names the step.
        using var box = new Sandbox("next-action");
        var only = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        // The default step is a sentence a person can act on, not the policy list the checkpoint used to carry.
        Assert.Contains("Retry the request", RequestEngine.DefaultNextAction, StringComparison.Ordinal);
        Assert.DoesNotContain("authorization", RequestEngine.DefaultNextAction, StringComparison.OrdinalIgnoreCase);
        // A real failure writes a concrete step too, whichever branch of the checkpoint it lands in.
        var checkpoint = Assert.Single(session.RecoveryCheckpoints);
        Assert.DoesNotContain("authorization", checkpoint.NextAction, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_ordinary_failure_names_one_step_the_user_can_take()
    {
        // The checkpoint used to tell the user to continue "after destination, capability, privacy and invocation-budget authorization",
        // which is internal policy and nothing a person can do. It now names the step.
        using var box = new Sandbox("next-action");
        var only = new FixtureAdapter("first", box.Platform, async (_, token) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { }
            return new() { Outcome = RunOutcome.Cancelled, Reason = "Provider execution cancelled." };
        });
        var session = await DeliveryEngine(box, only, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)).RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        // The default step is a sentence a person can act on, not the policy list the checkpoint used to carry.
        Assert.Contains("Retry the request", RequestEngine.DefaultNextAction, StringComparison.Ordinal);
        Assert.DoesNotContain("authorization", RequestEngine.DefaultNextAction, StringComparison.OrdinalIgnoreCase);
        // A real failure writes a concrete step too, whichever branch of the checkpoint it lands in.
        var checkpoint = Assert.Single(session.RecoveryCheckpoints);
        Assert.DoesNotContain("authorization", checkpoint.NextAction, StringComparison.OrdinalIgnoreCase);
    }
}
