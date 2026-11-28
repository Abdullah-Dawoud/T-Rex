using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexCollaborationIntegrityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Review_is_read_only_and_detects_a_same_size_dependency_edit(bool changeInput)
    {
        using var box = new Sandbox("collaboration-integrity");
        var file = Path.Combine(box.Project, "design.txt");
        var writer = new LocalAdapter("writer", box.Platform, invocation =>
        {
            if (!invocation.Prompt.Contains("YOUR ASSIGNMENT:"))
                return File.Exists(file)
                    ? """{"goal_status":"COMPLETE","reason":"Check results.","tasks":[]}"""
                    : """{"goal_status":"CONTINUE","reason":"Produce and review.","tasks":[{"id":"write","title":"Produce","objective":"Write design.txt","executor":"writer","dependencies":[],"affected_files":["design.txt"]},{"id":"review","title":"Review","objective":"ROLE: reviewer. Review design.txt","executor":"Auto","dependencies":["write"],"affected_files":[]}]}""";
            File.WriteAllText(file, "first");
            return """{"result":"Wrote design.txt"}""";
        });
        AgentInvocation? received = null;
        var reader = new LocalAdapter("reader", box.Platform, invocation =>
        {
            received = invocation;
            if (changeInput)
            {
                var timestamp = File.GetLastWriteTimeUtc(file);
                File.WriteAllText(file, "other");
                File.SetLastWriteTimeUtc(file, timestamp);
            }
            return """{"result":"Read design.txt"}""";
        });
        var writerMember = new TeamMember(writer, null, null, true, PrivacyKind.Local);
        var readerMember = new TeamMember(reader, null, null, true, PrivacyKind.Local);
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "Produce and review design.txt.", Leader = writerMember, Members = [writerMember, readerMember],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
        }, new AgentRegistry(box.Platform, [writer, reader]), new ScriptedHost(), store).RunAsync(default);

        Assert.NotNull(received);
        Assert.False(received.AllowWrites);
        Assert.Contains("RESULTS OF EARLIER TASKS", received.Prompt);
        var saved = store.Load(session.Id)!;
        var review = Assert.Single(saved.Tasks, task => task.Agent == "reader");
        Assert.Equal(changeInput ? TaskState.RepairRequired : TaskState.Done, review.State);
        if (changeInput)
        {
            Assert.Contains("design.txt", review.Verification);
            Assert.Contains("changed", review.Verification);
            Assert.False(SessionStatusText.IsSuccessful(saved.Status));
        }
    }

    private sealed class LocalAdapter(string id, IPlatformService platform, Func<AgentInvocation, string> reply)
        : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => id;
        public override string Name => id;
        public override string Provider => "Local test";
        public override string Description => "Deterministic adapter";
        public override IReadOnlySet<Capability> Capabilities { get; } =
            new HashSet<Capability> { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles, Capability.CodeReview };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override AgentDetection Detect(IPlatformService service) => new() { Id = id, Name = id, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "Local test";
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken token)
            => Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = reply(invocation) });
    }
}
