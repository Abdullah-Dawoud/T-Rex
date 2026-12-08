using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Review item 1: a call that is sent with allowWrites false (planning, chat, review) must not be launched in a mode where the agent can
/// change project files, because the engine takes no snapshot for that call and would not ask the user to review anything.
/// </summary>
public sealed class CallWritePermissionTests
{
    [Fact]
    public async Task A_planning_call_on_an_agent_that_can_write_is_launched_read_only()
    {
        using var box = new Sandbox("planning-read-only");
        var launches = new List<(bool SwitchedOff, bool AllowWrites)>();
        var adapter = new Adapter("first", box.Platform, invocation =>
        {
            lock (launches) launches.Add((invocation.WritesSwitchedOff, invocation.AllowWrites));
            return Task.FromResult(Ok("""{"goal_status":"COMPLETE","reason":"The fixture was read","verification":"Fixture read","tasks":[]}"""));
        });
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Read the fixture and report what it says.",
            Intent = new(RequestKind.Build, NeededCapability.ReadProject, "Fixture"),
            Members = [member], Leader = member, ProjectWritesAllowed = true, AllowCommands = false,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotEmpty(launches);
        // The first call is planning: the engine sends it with allowWrites false, which is the fact every adapter turns into its own read-only
        // mode. The user switched nothing off, so WritesSwitchedOff stays false and the model is not told otherwise.
        Assert.False(launches[0].AllowWrites);
        Assert.False(launches[0].SwitchedOff);
    }

    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private sealed class Adapter(string id, IPlatformService platform, Func<AgentInvocation, CancellationToken, Task<AgentRunResult>> run)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public Adapter(string id, IPlatformService platform, Func<AgentInvocation, Task<AgentRunResult>> run)
            : this(id, platform, (invocation, _) => run(invocation)) { }

        public int Calls;
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Local fixture";
        public override string Description => "No paid model";
        public override int MaxConcurrentRuns => 1;
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning, Capability.WriteFiles };
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        protected override string[] CommandNames => [];
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Interlocked.Increment(ref Calls); return run(invocation, cancellationToken); }
    }
}
