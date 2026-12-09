using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Item 166: on the tester's stopped run the row said "Stopped by you" and the card said "Cancelled by you", but the step underneath said "Not run:
/// you did not allow file changes for this request." A stop answers the open approval as a refusal, because the approval enum has no "stopped" value,
/// so a refusal sentence was written on a run the person had stopped.
/// </summary>
public sealed class StoppedRunRefusalTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"one","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";
    private const string WriteTitle = "Allow agents to change files?";

    [Fact]
    public async Task A_run_the_person_stopped_never_carries_a_refusal_sentence()
    {
        using var box = new Sandbox("stopped-run-refusal");
        using var stop = new CancellationTokenSource();
        var host = new ScriptedHost
        {
            Decide = request =>
            {
                if (request.Title != WriteTitle) return ApprovalDecision.Allow;
                // The person presses Stop while the file-changes question is open: the token cancels, and the host answers the way a host shutting
                // the run down does.
                stop.Cancel();
                return ApprovalDecision.Stopped;
            },
        };
        var engine = Engine(box, host);
        try { await engine.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(90)); }
        catch (OperationCanceledException) { }

        Assert.Equal(1, host.ApprovalTitles.Count(title => title == WriteTitle));
        AssertStoppedNotRefused(engine);
    }

    [Fact]
    public async Task A_host_that_answers_Stopped_is_not_recorded_as_a_refusal()
    {
        // The enum carries the answer now, so the engine reads it rather than inferring a stop from the token. A host that says Stopped and has not
        // yet cancelled its token is the same act, and must not be written down as a refusal.
        using var box = new Sandbox("stopped-run-decision");
        var host = new ScriptedHost { Decide = request => request.Title == WriteTitle ? ApprovalDecision.Stopped : ApprovalDecision.Allow };
        var engine = Engine(box, host);
        await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Equal(1, host.ApprovalTitles.Count(title => title == WriteTitle));
        AssertStoppedNotRefused(engine);
    }

    private static void AssertStoppedNotRefused(RequestEngine engine)
    {
        var task = engine.Session.Tasks.Single();
        Assert.Equal(TaskState.Cancelled, task.State);
        Assert.Equal("Cancelled by you.", task.Error);
        var words = string.Join("\n", engine.Session.Timeline.Select(entry => entry.Text))
            + "\n" + string.Join("\n", engine.Session.Events.Select(item => item.Title + " " + item.Detail));
        Assert.DoesNotContain("did not allow", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("You denied the change", words);
    }

    private static RequestEngine Engine(Sandbox box, IEngineHost host)
    {
        var adapter = new FixtureAdapter("first", box.Platform, invocation => invocation.Label == "planning"
            ? new() { Outcome = RunOutcome.Ok, Text = Plan }
            : new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        return new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader], Leader = leader, AskBeforeWrites = true, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, ApprovalMode = ApprovalMode.AskEveryTime,
        }, new AgentRegistry(box.Platform, [adapter]), host);
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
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
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(reply(invocation));
    }
}
