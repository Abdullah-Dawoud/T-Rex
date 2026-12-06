using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 45: the stall guard stops a call that stays silent. A call that still returns a real result as the guard fires keeps that
/// result. A stalled call that had started work (a command) is not offered to another agent, and the timeline says the work may have run.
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
