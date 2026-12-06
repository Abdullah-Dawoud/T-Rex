using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 46: a run whose only write is seen in T-Rex's own project comparison (the agent reported no tool, command or file events)
/// is not treated as a run that did nothing. The comparison's file-change events carry the task id, so the task is not handed to a
/// replacement on the claim that it changed nothing.
/// </summary>
public sealed class ProjectDiffActivityTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";

    [Fact]
    public async Task A_write_seen_only_in_the_project_comparison_is_not_before_work_and_is_not_replaced()
    {
        using var box = new Sandbox("diff-activity");
        var calls = 0;
        var first = new SilentAdapter("first", box.Platform, _ =>
        {
            if (++calls == 1) return new() { Outcome = RunOutcome.Ok, Text = Plan };
            // Writes a file outside its declared scope and reports nothing: no tool, command or file event.
            File.WriteAllText(Path.Combine(box.Project, "b.txt"), "written without a reported event");
            return new() { Outcome = RunOutcome.Failed, Reason = "Provider error after writing", FallbackEligible = true };
        });
        var next = new SilentAdapter("next", box.Platform, _ => new() { Outcome = RunOutcome.Ok, Text = "must not take over" });
        var leader = new TeamMember(first, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader, new TeamMember(next, null, null, true, PrivacyKind.Local)], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [first, next]), new ScriptedHost());
        var session = await engine.RunAsync(default);

        var task = Assert.Single(session.Tasks, item => item.Title == "Write A");
        Assert.Contains(session.Events, item => item.Kind == RuntimeEventKind.FileChanged && item.Path == "b.txt" && item.TaskId == task.Id);
        Assert.DoesNotContain(next.Calls, call => call.Prompt.Contains("Write a.txt", StringComparison.Ordinal));
        Assert.Contains(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
    }

    private sealed class SilentAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply) : CliAgentAdapter(new ProcessRunner(platform), platform)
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
        { Calls.Add(invocation); return Task.FromResult(reply(invocation)); }
    }
}
