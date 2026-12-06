using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 49: when the user allows a command an agent was denied, the call continues instead of starting over from the original
/// prompt. The next attempt is told what the previous one already did (a file it wrote) and is recorded as a continuation, so the file is
/// not written twice. A call whose work T-Rex cannot fully describe (a command whose end was never reported) is not run again.
/// </summary>
public sealed class DeniedCommandContinuationTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"write","title":"Write A","objective":"Write a.txt and run the tests","executor":"first","dependencies":[],"affected_files":["a.txt"]}]}""";
    private const string Continuation = "CONTINUATION AFTER AN ALLOWED COMMAND";

    private static void Command(AgentInvocation invocation, string id, string command, bool ended)
    {
        invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, "Bash: " + command)
            { Surface = AgentSurface.Terminal, Id = id, Detail = command, NativeType = "assistant/tool_use" });
        if (ended)
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, "Bash failed")
                { Surface = AgentSurface.Terminal, Id = id, EventKind = Trex.Core.Sessions.RuntimeEventKind.Error, NativeType = "user/tool_result" });
    }

    private static (RequestEngine Engine, ScriptedHost Host) Engine(Sandbox box, FixtureAdapter first)
    {
        var leader = new TeamMember(first, null, null, true, PrivacyKind.Local);
        var host = new ScriptedHost();
        return (new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt and run the tests", Members = [leader], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [first]), host), host);
    }

    [Fact]
    public async Task An_allowed_command_continues_the_call_without_writing_the_file_twice()
    {
        using var box = new Sandbox("denied-continue");
        var file = Path.Combine(box.Project, "a.txt");
        var taskCalls = new List<AgentInvocation>();
        var first = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = Plan };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = "{}" };
            taskCalls.Add(invocation);
            if (taskCalls.Count == 1 || !invocation.Prompt.Contains(Continuation, StringComparison.Ordinal))
            {
                // The agent writes its file, then is denied the test command; the run itself finishes.
                File.AppendAllText(file, "write\n");
                Command(invocation, "deny-" + taskCalls.Count, "npm test", ended: true);
                return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Wrote a.txt. The tests were not run."}""", DeniedCommands = ["npm test"] };
            }
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Ran the tests."}""" };
        });
        var (engine, host) = Engine(box, first);
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Equal("write\n", File.ReadAllText(file));
        Assert.Equal(2, taskCalls.Count);
        var continued = taskCalls[1];
        Assert.Contains(Continuation, continued.Prompt);
        Assert.Contains("a.txt", continued.Prompt[continued.Prompt.IndexOf(Continuation, StringComparison.Ordinal)..]);
        Assert.Contains("npm test (denied, not run)", continued.Prompt);
        Assert.Contains("npm test", continued.ApprovedCommands);
        Assert.Contains(session.Runs, run => run.Purpose.Contains("continuation after an allowed command", StringComparison.Ordinal));
        var question = Assert.Single(host.ApprovalList, request => request.Payload == "npm test");
        Assert.Contains("had already changed 1 file(s)", question.Detail);
    }

    [Fact]
    public async Task A_call_with_a_command_whose_end_is_unknown_is_not_run_again()
    {
        using var box = new Sandbox("denied-unknown");
        var taskCalls = 0;
        var first = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = Plan };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = "{}" };
            taskCalls++;
            Command(invocation, "build-1", "make build", ended: false);
            Command(invocation, "deny-1", "npm test", ended: true);
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Started the build."}""", DeniedCommands = ["npm test"] };
        });
        var (engine, host) = Engine(box, first);
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Equal(1, taskCalls);
        Assert.DoesNotContain(host.ApprovalList, request => request.Payload == "npm test");
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("is not run again", StringComparison.Ordinal));
    }

    private sealed class FixtureAdapter(string id, IPlatformService platform, Func<AgentInvocation, AgentRunResult> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>
            { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.CodeReview };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(reply(invocation));
    }
}
