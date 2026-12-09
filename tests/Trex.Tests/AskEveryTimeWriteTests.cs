using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 23: in Ask every time, every writing task asks before it changes files, also after an earlier yes. Choosing
/// "Trust this session" switches the request to Trust this session, so nothing routine is asked again.
/// </summary>
public sealed class AskEveryTimeWriteTests
{
    private const string Plan = """{"goal_status":"CONTINUE","reason":"Fixture","tasks":[{"id":"one","title":"Write A","objective":"Write a.txt","executor":"first","dependencies":[],"affected_files":["a.txt"]},{"id":"two","title":"Write B","objective":"Write b.txt","executor":"first","dependencies":["one"],"affected_files":["b.txt"]}]}""";
    private const string WriteTitle = "Allow agents to change files?";

    private static async Task<ScriptedHost> RunAsync(Sandbox box, ScriptedHost host, bool projectless = false)
    {
        var adapter = new FixtureAdapter("first", box.Platform, invocation =>
        {
            if (invocation.Label == "planning") return new() { Outcome = RunOutcome.Ok, Text = Plan };
            if (!invocation.Label.StartsWith("task-", StringComparison.Ordinal)) return new() { Outcome = RunOutcome.Ok, Text = "{}" };
            var file = invocation.Prompt.Contains("Write b.txt", StringComparison.Ordinal) ? "b.txt" : "a.txt";
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, file), "written");
            return new() { Outcome = RunOutcome.Ok, Text = $$"""{"result":"Wrote {{file}}"}""" };
        });
        var leader = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Write a.txt and b.txt", Members = [leader], Leader = leader, AskBeforeWrites = true, SnapshotBeforeWrites = false,
            MaxRounds = 1, AutomaticRecovery = false, ApprovalMode = ApprovalMode.AskEveryTime, Projectless = projectless,
        }, new AgentRegistry(box.Platform, [adapter]), host);
        await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));
        return host;
    }

    [Fact]
    public async Task Two_writing_tasks_ask_twice_before_changing_files()
    {
        using var box = new Sandbox("ask-every-time-writes");
        var host = await RunAsync(box, new ScriptedHost(ApprovalDecision.Allow));
        Assert.Equal(2, host.ApprovalTitles.Count(title => title == WriteTitle));
        Assert.True(File.Exists(Path.Combine(box.Project, "b.txt")));
    }

    [Fact]
    public async Task A_projectless_write_card_names_no_folder_in_its_sentence_summary_or_payload()
    {
        // The tester's card read "in the project \"<32-char id>\"" and "write-project ~/.local/share/trex/workspaces/<32-char id>" for a chat with no project.
        using var box = new Sandbox("ask-every-time-projectless");
        var host = await RunAsync(box, new ScriptedHost(ApprovalDecision.Allow), projectless: true);
        var card = host.ApprovalList.First(request => request.Title == WriteTitle);
        var folder = Path.GetFileName(box.Project.TrimEnd('/', '\\'));
        Assert.Equal("The plan changes files in a temporary workspace folder.", card.Detail);
        Assert.Equal("write-project in the temporary workspace folder", card.Payload);
        Assert.DoesNotContain(folder, card.Summary);
        Assert.DoesNotContain(folder, card.Detail + card.Payload);
        Assert.DoesNotContain(box.Project, card.Detail + card.Payload + card.Summary);
    }

    [Fact]
    public async Task The_card_that_follows_the_file_changes_card_names_that_request_and_only_what_it_adds()
    {
        // The tester saw two cards in a row in Ask every time: "Allow agents to change files?" and then "Allow OpenCode to run #1? - change r45d.txt;
        // run commands", which asked for the same file again and said nothing about the answer just given. The second card now belongs to that request
        // and lists only what the first one did not cover.
        using var box = new Sandbox("ask-every-time-second-card");
        var host = await RunAsync(box, new ScriptedHost(ApprovalDecision.Allow));
        Assert.Contains(WriteTitle, host.ApprovalTitles);
        // A task that needs more than the write card covered still asks, but it says which request it belongs to and lists only what is new.
        var after = host.ApprovalList.Where(request => request.Title != WriteTitle).ToArray();
        Assert.NotEmpty(after);
        foreach (var request in after)
        {
            Assert.Contains("same request you just allowed", request.Detail);
            Assert.DoesNotContain("change a.txt", request.Detail);
            Assert.DoesNotContain("change b.txt", request.Detail);
        }
    }

    [Fact]
    public async Task Trust_this_session_stops_the_questions()
    {
        using var box = new Sandbox("ask-every-time-trust");
        var host = await RunAsync(box, new ScriptedHost(ApprovalDecision.AllowForSession));
        // The first question is answered with Trust this session; nothing routine is asked after it.
        Assert.Equal(1, host.ApprovalRequests);
        Assert.True(File.Exists(Path.Combine(box.Project, "a.txt")));
        Assert.True(File.Exists(Path.Combine(box.Project, "b.txt")));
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
