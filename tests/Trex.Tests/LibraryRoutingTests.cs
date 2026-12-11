using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// Regression: with Auto on, skills, connected tools and programs were often not used. The library was offered to the planner only when
/// Auto matched a team from the request's words, and a skill that did reach an agent was presented as optional. These tests pin that the
/// library is offered in every team mode, that a chosen skill or tool reaches that step's agent invocation and nothing else does, and
/// that the agent is told the skill was chosen for its step.
/// </summary>
public sealed class LibraryRoutingTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static InstalledSkill Installed(string id, SkillKind kind = SkillKind.Instructions, string guidance = "", bool explicitOnly = false) =>
        new() { Id = id, Manifest = new SkillManifest { Id = id, Name = id + " name", Kind = kind, Description = id + " description", Guidance = guidance,
            ExplicitInvocationOnly = explicitOnly, InvocationCommand = explicitOnly ? "/" + id : "" } };

    [Fact]
    public void The_library_is_offered_whatever_the_team_mode_and_leaves_out_only_chosen_routed_and_unpermitted_entries()
    {
        var installed = new[] { Installed("video"), Installed("gmail", SkillKind.Mcp), Installed("playwright-mcp", SkillKind.Mcp), Installed("picked"), Installed("denied"), Installed("caveman", explicitOnly: true) };
        var permitted = installed.Select(skill => skill.Id).Where(id => id != "denied").ToHashSet();
        var library = SkillSelection.LibraryCandidates(installed, projectSkills: null, overrides: null, permitted, chosen: ["picked"], routedTools: ["playwright-mcp"]);
        Assert.Equal(["video", "gmail"], library.Select(skill => skill.Id));
    }

    [Fact]
    public void A_connected_tool_is_described_as_a_tool_with_when_it_fits()
    {
        var tool = SkillSelection.Describe(Installed("gmail", SkillKind.Mcp, "Use when the task reads or drafts the user's mail."));
        Assert.Equal(CapabilityKind.Tool, tool.Kind);
        Assert.Contains("When it fits: Use when the task reads or drafts", tool.Description);
        Assert.Equal(CapabilityKind.Skill, SkillSelection.Describe(Installed("video")).Kind);
    }

    [Fact]
    public void A_skill_chosen_for_the_step_is_presented_as_chosen_not_optional()
    {
        var chosen = new SkillContext("video", "Video", "Makes videos", "folder", null) { Assigned = true, AssignedReason = "the step renders a clip" };
        var optional = new SkillContext("notes", "Notes", "Summarises notes", "folder2", null);
        var prompt = CliAgentAdapter.WithSkills("Do it", [chosen, optional]);
        Assert.Contains("SKILLS CHOSEN FOR THIS TASK", prompt);
        Assert.Contains("Chosen because: the step renders a clip", prompt);
        Assert.Contains("OTHER SKILLS (optional guidance", prompt);
        Assert.True(prompt.IndexOf("- Video:", StringComparison.Ordinal) < prompt.IndexOf("OTHER SKILLS", StringComparison.Ordinal));
    }

    private static readonly SkillContext VideoSkill = new("video-skill", "Video Skill", "Makes short videos through a hosted API", "folder-video", "Video instructions");
    private static readonly SkillContext NotesSkill = new("notes-skill", "Notes Skill", "Summarises notes", "folder-notes", "Notes instructions");
    private static readonly McpServerSpec MailServer = new("gmail", "npx", ["-y", "gmail-mcp"], new Dictionary<string, string>(), SkillId: "gmail-mcp");

    private static async Task<(Session Session, FixtureAdapter Worker)> RunAsync(Sandbox box, string plan, ScriptedHost? host = null, IReadOnlySet<string>? needConsent = null)
    {
        var leader = FixtureAdapter.Member(box.Platform, "leader", true, run: invocation =>
            Ok(invocation.Prompt.Contains("TASK RESULTS:\n[{") ? Done : plan));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => Ok("""{"result":"done"}"""));
        var candidates = CapabilityCandidateSet.Build([
            new(CapabilityKind.Skill, VideoSkill.Id, VideoSkill.Name, VideoSkill.Description),
            new(CapabilityKind.Skill, NotesSkill.Id, NotesSkill.Name, NotesSkill.Description),
            new(CapabilityKind.Tool, "gmail-mcp", "Gmail", "Reads and drafts mail")]);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "Make a short product video and email it to me.", Leader = leader, Members = [leader, worker],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            CandidateCapabilities = candidates, CandidateSkills = [VideoSkill, NotesSkill], CandidateMcpServers = [MailServer],
            CandidatesNeedingConsent = needConsent ?? new HashSet<string>(),
        }, new AgentRegistry(box.Platform, [leader.Adapter, worker.Adapter]), host ?? new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        return (session, (FixtureAdapter)worker.Adapter);
    }

    [Fact]
    public async Task The_chosen_skill_and_tool_reach_that_steps_agent_as_chosen_and_nothing_else_is_forced()
    {
        using var box = new Sandbox("library-routing");
        var (session, worker) = await RunAsync(box,
            """{"goal_status":"CONTINUE","reason":"Two steps.","tasks":[{"id":"render","title":"Render the video","objective":"Render the video","executor":"worker","difficulty":"moderate","dependencies":[],"affected_files":[],"capabilities":["video-skill"],"capability_reason":"it renders clips through a hosted API"},{"id":"mail","title":"Email the video","objective":"Email the video","executor":"worker","difficulty":"routine","dependencies":["render"],"affected_files":[],"capabilities":["gmail-mcp"],"capability_reason":"it sends mail"}]}""");
        Assert.Equal(2, session.Tasks.Count);
        var render = Assert.Single(worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nRender the video"));
        var skill = Assert.Single(render.Skills);
        Assert.Equal("video-skill", skill.Id);
        Assert.True(skill.Assigned);
        Assert.Equal("it renders clips through a hosted API", skill.AssignedReason);
        Assert.DoesNotContain(render.McpServers, server => server.SkillId == "gmail-mcp");
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Video Skill (skill). Why: it renders clips through a hosted API", render.Prompt);
        Assert.Contains("OTHER LIBRARY ENTRIES", render.Prompt);

        var mail = Assert.Single(worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nEmail the video"));
        Assert.Empty(mail.Skills);
        Assert.Contains(mail.McpServers, server => server.SkillId == "gmail-mcp");
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Gmail (connected tool)", mail.Prompt);
        // The unchosen skill reached no one.
        Assert.DoesNotContain(worker.Invocations.SelectMany(invocation => invocation.Skills), item => item.Id == "notes-skill");
    }

    private const string MailPlan = """{"goal_status":"CONTINUE","reason":"One step.","tasks":[{"id":"mail","title":"Email the video","objective":"Email the video","executor":"worker","difficulty":"routine","dependencies":[],"affected_files":[],"capabilities":["gmail-mcp"],"capability_reason":"it sends mail"}]}""";

    /// <summary>
    /// Regression: a service the user had just connected (permissions "ask each time") was dropped from the library unless Full Access or
    /// Trust this session was on, so the planner never saw it. It now stays a candidate, and the user is asked once before the step it was
    /// chosen for: allowed, it reaches the agent; refused, it reaches no one and the agent is told so.
    /// </summary>
    [Fact]
    public async Task A_connected_service_that_asks_each_time_is_offered_and_asked_about_once_before_its_step()
    {
        using var box = new Sandbox("library-consent-allow");
        var host = new ScriptedHost(ApprovalDecision.Allow);
        var (_, worker) = await RunAsync(box, MailPlan, host, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gmail-mcp" });
        Assert.Single(host.ApprovalList, request => request.Title == "Use Gmail for this request?");
        var mail = Assert.Single(worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nEmail the video"));
        Assert.Contains(mail.McpServers, server => server.SkillId == "gmail-mcp");
    }

    [Fact]
    public async Task A_refused_connected_service_reaches_no_agent_and_the_agent_is_told()
    {
        using var box = new Sandbox("library-consent-deny");
        var host = new ScriptedHost(ApprovalDecision.Deny);
        var (session, worker) = await RunAsync(box, MailPlan, host, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gmail-mcp" });
        Assert.Contains(host.ApprovalList, request => request.Title == "Use Gmail for this request?");
        Assert.DoesNotContain(worker.Invocations.SelectMany(invocation => invocation.McpServers), server => server.SkillId == "gmail-mcp");
        Assert.Contains(worker.Invocations, invocation => invocation.Prompt.Contains("NOT SUPPLIED AFTER ALL: gmail-mcp"));
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Gmail was not allowed"));
    }

    [Fact]
    public void Forgetting_a_sign_in_deletes_every_oauth_value_it_saved()
    {
        var store = new MemoryStore();
        foreach (var name in Trex.Core.Connections.McpOAuthStore.Names) store.Set(SkillManager.SecretKey("hosted", name), "value");
        store.Set(SkillManager.SecretKey("other", Trex.Core.Connections.McpOAuthStore.RefreshToken), "keep");
        Trex.Core.Connections.McpOAuthStore.Forget(store, "hosted");
        Assert.Equal([SkillManager.SecretKey("other", Trex.Core.Connections.McpOAuthStore.RefreshToken)], store.Keys());
    }

    /// <summary>
    /// Regression: Google Workspace's server kept its Gmail refresh token under the user's home folder, outside T-Rex, where Disconnect and
    /// Remove never reached it. T-Rex now points it at a folder of its own and deletes that folder when the connection goes.
    /// </summary>
    [Fact]
    public void A_server_that_keeps_its_own_sign_in_is_pointed_at_a_trex_folder_that_disconnect_deletes()
    {
        using var box = new Sandbox("library-credentials-folder");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Google Workspace", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>(), id: "workspace-mcp");
        var spec = core.Skills.SpecFor(skill)!;
        var folder = spec.SecretEnvironment["WORKSPACE_MCP_CREDENTIALS_DIR"];
        Assert.StartsWith(Path.GetFullPath(box.Platform.Paths.DataRoot), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(Path.Combine(folder, "someone.json"), "{}");
        core.Skills.Disconnect(skill.Id, skill.Manifest);
        Assert.False(Directory.Exists(folder));
    }

    private sealed class MemoryStore : Trex.Core.Platform.ISecureStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string Mechanism => "memory";
        public bool IsOsProtected => true;
        public bool Set(string key, string value) { _values[key] = value; return true; }
        public string? Get(string key) => _values.GetValueOrDefault(key);
        public bool Delete(string key) => _values.Remove(key);
        public IReadOnlyList<string> Keys() => [.. _values.Keys];
    }
}
