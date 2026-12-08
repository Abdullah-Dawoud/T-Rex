using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Release audit P2-11: the blocked-dispatch path had no test, and it decides whether a refused call counts as a failed attempt, which
/// decides whether a task is retried, handed on, or reported as failed. This pins what a budget refusal does and does not do.
/// </summary>
public sealed class BlockedDispatchBudgetTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"one","title":"Write a.txt","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";

    [Fact]
    public async Task A_dispatch_the_budget_refuses_never_reaches_the_agent_and_is_reported()
    {
        using var box = new Sandbox("blocked-dispatch");
        var labels = new List<string>();
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            lock (labels) labels.Add(invocation.Label);
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = Plan };
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "a.txt"), "written");
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, Budget = new CollaborationBudget { MaximumInvocations = 1 },
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost(ApprovalDecision.Allow));
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        // Planning used the one allowed call; the task itself never reached the agent, so no slot was spent on a refused dispatch.
        lock (labels) Assert.Equal(["planning"], labels);
        Assert.False(File.Exists(Path.Combine(box.Project, "a.txt")));
        // The refusal is not a silent stop: the person is told why the work stopped.
        var said = session.Timeline.Select(entry => entry.Text)
            .Concat(session.Outcome?.WhatHappened ?? [])
            .Concat(session.Outcome?.Recovery.Select(option => option.Detail) ?? [])
            .ToList();
        Assert.Contains(said, text => text.Contains("budget", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(SessionStatus.Complete, session.Status);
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
            System.Threading.Tasks.Task.FromResult(reply(invocation));
    }
}
