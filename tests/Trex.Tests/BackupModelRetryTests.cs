using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 44: when a completed dispatch reports that the provider rejected the model (OpenCode's provider.no-route), the same
/// agent's configured backup model runs the task. The retry carries its reason in the dispatch key, so the replay guard does not refuse it
/// as a duplicate. The guard still refuses a genuine duplicate dispatch.
/// </summary>
public sealed class BackupModelRetryTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";

    [Fact]
    public async Task A_model_rejected_by_a_completed_dispatch_moves_to_the_backup_model_once()
    {
        using var box = new Sandbox("backup-model");
        var taskModels = new List<string?>();
        var first = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = Plan };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = "{}" };
            lock (taskModels) taskModels.Add(invocation.Model);
            if (invocation.Model == "fixture-main")
                return new() { Outcome = RunOutcome.Failed, Reason = "No provider route for this model.", FallbackEligible = true,
                    Failure = new(AgentAvailabilityState.AdapterConfigurationError, "provider.no-route") };
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "a.txt"), "written");
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt"}""" };
        });
        var leader = new TeamMember(first, "fixture-main", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt", Members = [leader], Leader = leader, AskBeforeWrites = false, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, BackupModels = new Dictionary<string, string> { ["first"] = "fixture-backup" },
        }, new AgentRegistry(box.Platform, [first]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Equal(["fixture-main", "fixture-backup"], taskModels);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Retrying on the backup model fixture-backup", StringComparison.Ordinal));
        Assert.Contains(session.Dispatches, dispatch => dispatch.Purpose.Contains("(backup model fixture-backup)", StringComparison.Ordinal));
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("already dispatched", StringComparison.Ordinal));
        Assert.Contains(session.Runs, run => run.Model == "fixture-backup" && run.Outcome == nameof(RunOutcome.Ok));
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
