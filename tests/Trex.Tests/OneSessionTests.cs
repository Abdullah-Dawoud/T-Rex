using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Skills;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>With one agent the work is one session: no planning call, no review call by the same agent, and questions answered inside it.</summary>
public sealed class OneSessionTests
{
    private const string Work = """{"result":"Made notes.txt and opened it once."}""";

    [Fact]
    public async Task One_agent_does_the_whole_request_in_one_session()
    {
        using var box = new Sandbox("one-session");
        var (session, agent, _) = await RunAsync(box, "Write notes.txt with three ideas", _ => Task.FromResult(Work));
        Assert.Equal(SessionStatus.Complete, session.Status);
        var prompt = Assert.Single(agent.Prompts);
        Assert.Contains("Write notes.txt with three ideas", prompt);
        Assert.Equal("Made notes.txt and opened it once.", session.Outcome!.Reason);
        Assert.Single(session.Tasks);
    }

    [Fact]
    public async Task With_a_team_the_lead_starts_and_knows_who_can_take_parts()
    {
        using var box = new Sandbox("two-agents");
        var (session, agent, _) = await RunAsync(box, "Write notes.txt", _ => Task.FromResult(Work), members: 2);
        Assert.Contains("Agent two", Assert.Single(agent.Prompts));
        Assert.Equal(SessionStatus.Complete, session.Status);
    }

    [Theory]
    [InlineData("Write notes.txt", RoutingPreset.Balanced)]
    [InlineData("Ask Agent two to write notes.txt", RoutingPreset.BestQuality)]
    public async Task Work_the_person_spread_or_gave_to_someone_is_still_planned_for(string request, RoutingPreset routing)
    {
        using var box = new Sandbox("two-planned");
        var (_, agent, _) = await RunAsync(box, request, _ => Task.FromResult("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Read.","tasks":[]}"""), members: 2, routing: routing);
        Assert.Contains("goal_status", agent.Prompts[0]);
    }

    [Fact]
    public async Task Sensitive_work_keeps_its_plan_and_its_review()
    {
        using var box = new Sandbox("one-sensitive");
        var (_, agent, _) = await RunAsync(box, "Change the login check", _ => Task.FromResult("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Read.","tasks":[]}"""),
            intent: new(RequestKind.Build, NeededCapability.EditProject, "Fixture") { Sensitive = ["authentication"] });
        Assert.Contains("goal_status", agent.Prompts[0]);
    }

    [Theory]
    [InlineData("poster.txt", false)]
    [InlineData("auth/check.txt", true)]
    public async Task In_a_team_the_files_really_changed_decide_whether_a_review_follows(string file, bool reviewed)
    {
        using var box = new Sandbox("one-team");
        var (_, agent, _) = await RunAsync(box, "Make what I described", invocation =>
        {
            if (invocation.Prompt.StartsWith("You are", StringComparison.Ordinal)) return Task.FromResult("""{"goal_status":"COMPLETE","reason":"Done.","verification":"Read.","tasks":[]}""");
            var path = Path.Combine(box.Project, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "made");
            return Task.FromResult(Work);
        }, team: "graphic-design-photo");
        Assert.Equal(reviewed, agent.Prompts.Count > 1);
        Assert.DoesNotContain("TEAM BRIEF", agent.Prompts[0]);
    }

    [Fact]
    public async Task Very_large_work_can_come_back_as_parts()
    {
        using var box = new Sandbox("one-parts");
        var calls = 0;
        string Write(string file) { File.WriteAllText(Path.Combine(box.Project, file), "text"); return """{"result":"Written."}"""; }
        var (session, agent, _) = await RunAsync(box, "Write a book", _ => Task.FromResult(++calls switch
        {
            1 => """{"result":"Outline ready.","tasks":[{"id":"a","title":"Part one","objective":"Write part one","dependencies":[],"affected_files":["a.txt"]},{"id":"b","title":"Part two","objective":"Write part two","dependencies":[],"affected_files":["b.txt"]}]}""",
            2 => Write("a.txt"), 3 => Write("b.txt"),
            _ => """{"goal_status":"COMPLETE","reason":"Both parts are written.","verification":"Read both.","tasks":[]}""",
        }));
        Assert.True(agent.Prompts.Count == 4, string.Join("\n=====\n", agent.Prompts));
        Assert.Equal(3, session.Tasks.Count);
        Assert.Equal(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task A_question_is_answered_inside_the_session_without_a_second_run()
    {
        using var box = new Sandbox("one-question");
        var said = "";
        var (session, agent, host) = await RunAsync(box, "Make a poster, show me the plan first", async invocation =>
        {
            var server = Assert.Single(invocation.McpServers);
            Assert.Contains("ask_person", (await PostAsync(server, "tools/list", new { })).GetRawText());
            said = (await PostAsync(server, "tools/call", new { name = "ask_person", arguments = new { questions = new[] { new { id = "plan", prompt = "Plan: a blue poster. Go on?", options = new[] { new { id = "yes", label = "Go on" }, new { id = "no", label = "Change it" } } } } } })).GetRawText();
            return Work;
        }, answers: ["yes"]);
        Assert.Contains("Go on", said);
        Assert.Contains("Plan: a blue poster", Assert.Single(host.Questions));
        Assert.Single(agent.Prompts);
        Assert.Contains("ask_person", agent.Prompts[0]);
        Assert.DoesNotContain("trex_question", agent.Prompts[0]);
        Assert.Equal(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public void A_whole_job_finds_its_ready_combination_and_one_shared_word_finds_none()
    {
        Assert.Equal(20, ToolLibrary.Workflows.Count);
        var found = AbilityFinder.Workflow("make a product promo video")!;
        Assert.Equal("Product video from scratch", found.Title);
        Assert.Contains("FFmpeg", found.Get.Keys);
        Assert.Equal("Messy table into a report", AbilityFinder.Workflow("clean a messy excel table; charts")!.Title);
        Assert.Null(AbilityFinder.Workflow("rename photos by date"));
        Assert.Null(AbilityFinder.Workflow("video"));
    }

    private static async Task<(Session Session, SessionAgent Agent, ScriptedHost Host)> RunAsync(Sandbox box, string request, Func<AgentInvocation, Task<string>> work,
        int members = 1, RequestIntent? intent = null, string[]? answers = null, RoutingPreset routing = RoutingPreset.BestQuality, string? team = null)
    {
        var agent = new SessionAgent(box.Platform, "one", work);
        var agents = new List<TeamMember> { new(agent, "fixture", null, true, PrivacyKind.Local) };
        if (members > 1) { var second = new SessionAgent(box.Platform, "two", work); agents.Add(new(second, "fixture", null, true, PrivacyKind.Local)); }
        var host = new ScriptedHost(ApprovalDecision.Allow, answers ?? []);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = request, Leader = agents[0], Members = agents, Department = team is null ? null : JobTeamCatalog.Get(team),
            AutoTeams = team is null ? null : new([team], new Dictionary<string, AutoTeamOption>()), StartInOneSession = true, Routing = routing, AskBeforeWrites = false, AllowCommands = false,
            Intent = intent ?? new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), McpProbe = new(box.Platform, new ProcessRunner(box.Platform)),
        }, new AgentRegistry(box.Platform, agents.Select(member => member.Adapter).ToArray()), host, new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        return (session, agent, host);
    }

    private static async Task<JsonElement> PostAsync(McpServerSpec spec, string method, object parameters)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url)
        { Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", spec.SecretEnvironment[spec.BearerEnvironmentVariable!]);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(body.Split('\n').LastOrDefault(line => line.StartsWith("data: ", StringComparison.Ordinal))?[6..] ?? body).RootElement.GetProperty("result").Clone();
    }

    private sealed class SessionAgent(IPlatformService platform, string id, Func<AgentInvocation, Task<string>> work) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<string> Prompts { get; } = [];
        public override bool TakesToolServers => true;
        public override string Id => id;
        public override string Name => "Agent " + id;
        public override string Provider => "Local";
        public override string Description => "Works in one session";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Mcp, Capability.Skills, Capability.WriteFiles, Capability.ReadFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local";
        public override AgentDetection Detect(IPlatformService service) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            lock (Prompts) Prompts.Add(invocation.Prompt);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = await work(invocation) };
        }
    }
}
