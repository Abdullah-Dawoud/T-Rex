using System.Diagnostics;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Tests;

public sealed class TrexRequestTimingTests
{
    [Fact]
    public void New_request_limits_are_unlimited_and_legacy_custom_durations_are_preserved()
    {
        var settings = new TrexSettings();
        var budget = new CollaborationBudget();
        Assert.Equal(Timeout.InfiniteTimeSpan, budget.MaximumPlanning);
        Assert.Equal(Timeout.InfiniteTimeSpan, budget.MaximumElapsed);
        Assert.Equal(Timeout.InfiniteTimeSpan, ExecutionLimitSettings.Limit(settings.TimeLimits.PlanningSeconds, settings.MaximumPlanningMinutes, 5));
        Assert.Equal(Timeout.InfiniteTimeSpan, ExecutionLimitSettings.Limit(settings.TimeLimits.ExecutionSeconds, settings.MaximumExecutionMinutes, 30));
        Assert.Equal(TimeSpan.FromHours(2), ExecutionLimitSettings.Limit(null, 120, 30));
        Assert.Equal(Timeout.InfiniteTimeSpan, ExecutionLimitSettings.Limit(0, 120, 30));
        Assert.Equal(TimeSpan.FromSeconds(12), ExecutionLimitSettings.Limit(12));
        var args = AntigravityAdapter.BuildArguments(new() { Prompt = "Fixture", WorkingDirectory = Path.GetTempPath(),
            Timeout = Timeout.InfiniteTimeSpan }, "fixture.log");
        Assert.Equal("0s", args[args.IndexOf("--print-timeout") + 1]);
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
        var gemini = GeminiCliAdapter.BuildArguments(new() { Prompt = "Fixture", WorkingDirectory = Path.GetTempPath(),
            AllowWrites = true, AllowCommands = true });
        Assert.Equal("auto_edit", gemini[gemini.IndexOf("--approval-mode") + 1]);
    }

    [Theory]
    [InlineData("Check out the reference and create a Blender scene. Keep layers in this order.", false)]
    [InlineData("Build a model and check out with my credit card.", true)]
    [InlineData("Please buy a Blender asset and save it here.", true)]
    [InlineData("Place an order for a new renderer subscription.", true)]
    public void Finance_gate_recognizes_transactions_not_modeling_language(string request, bool expected)
    {
        var intent = RequestClassifier.Classify(request, ChatMode.Build);
        Assert.Equal(expected, intent.Sensitive.Contains("Paying or buying something"));
    }

    [Fact]
    public async Task Planning_limit_stops_dispatch_without_consuming_the_remaining_execution_budget()
    {
        using var box = new Sandbox("planning-limit");
        var adapter = new WaitingPlanner(box.Platform);
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Build the requested files",
            Members = [member], Leader = member, Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            Budget = new() { MaximumPlanning = TimeSpan.FromMilliseconds(180), MaximumElapsed = TimeSpan.FromSeconds(20) } },
            new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(1, adapter.Calls);
        Assert.Contains("Planning time limit", session.Outcome!.Reason);
        Assert.Empty(session.BudgetExceededReason);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
        var dispatch = Assert.Single(session.Dispatches);
        Assert.True(dispatch.ActiveSeconds > 0);
        Assert.Equal(RunOutcome.TimedOut.ToString(), dispatch.Outcome);
    }

    private sealed class WaitingPlanner(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public int Calls { get; private set; }
        public override string Id => "waiting-planner";
        public override string Name => "Waiting planner";
        public override string Provider => "Fixture";
        public override string Description => "Fixture";
        protected override string[] CommandNames => [];
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles };
        public override AgentSetupInfo Setup => new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In process";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture" };
        public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken token)
        {
            Calls++;
            invocation.OnActivity?.Invoke(new(Trex.Core.Agents.ActivityKind.ToolStarted, "Read project fixture")
                { EventKind = Trex.Core.Sessions.RuntimeEventKind.FileRead });
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new() { Outcome = RunOutcome.Ok };
        }
    }

    [Fact]
    public async Task Submission_clock_includes_preparation_and_does_not_follow_wall_clock()
    {
        using var box = new Sandbox("monotonic-request");
        var core = box.Core();
        var members = core.BuildMembers(new() { Path = box.Project });
        var leader = members.First();
        var submitted = DateTimeOffset.UtcNow.AddDays(2); // Simulate a wall-clock reversal after submission.
        var stamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 3;
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Hello", Members = [leader], Leader = leader,
            SubmittedAt = submitted, SubmissionStamp = stamp, Intent = new(RequestKind.Chat, NeededCapability.None, "Synthetic fixture") },
            core.Registry, new ScriptedHost());
        Assert.Equal(submitted, engine.Session.CreatedAt);
        var before = engine.LiveElapsedSeconds; Assert.True(before >= 3); Assert.False(engine.TimingResumed);
        var result = await engine.RunAsync(default);
        Assert.NotNull(result.Outcome); Assert.Equal("Monotonic request", result.Outcome.ElapsedSource);
        Assert.True(result.Outcome.Seconds >= before); Assert.True(result.Outcome.Seconds < 60);
        Assert.NotNull(result.CompletedAt);
    }
}
