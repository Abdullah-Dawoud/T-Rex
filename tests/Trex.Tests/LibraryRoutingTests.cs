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
        Assert.Equal("Use when the task reads or drafts the user's mail.", tool.Description);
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
        var skill = Assert.Single(render.Skills, item => item.Assigned);
        Assert.Equal("video-skill", skill.Id);
        Assert.True(skill.Assigned);
        Assert.Equal("it renders clips through a hosted API", skill.AssignedReason);
        Assert.DoesNotContain(render.McpServers, server => server.SkillId == "gmail-mcp");
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Video Skill (skill). Why: it renders clips through a hosted API", render.Prompt);
        Assert.Contains("OTHER LIBRARY ENTRIES", render.Prompt);

        var mail = Assert.Single(worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nEmail the video"));
        Assert.DoesNotContain(mail.Skills, item => item.Assigned);
        Assert.Contains(mail.McpServers, server => server.SkillId == "gmail-mcp");
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Gmail (connected tool)", mail.Prompt);
        // The unchosen skill reached no one.
        Assert.DoesNotContain(worker.Invocations.SelectMany(invocation => invocation.Skills), item => item.Id == "notes-skill" && item.Assigned);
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

    /// <summary>
    /// Regression: the request classifier knew only English, so "اعملي ويب سايت ب html لبيع الزهور" was answered directly as a question:
    /// no plan, no team, no skill and no connected tool, which is what the user saw with Auto on.
    /// </summary>
    [Theory]
    [InlineData("اعملي ويب سايت ب html  لبيع الزهور")]
    [InlineData("ابنيلي لعبة بسيطة في المتصفح")]
    [InlineData("صمم صفحة هبوط لمطعم")]
    [InlineData("ممكن تعملي موقع لشركتي؟")]
    [InlineData("عدل الكود وصلح الأخطاء")]
    [InlineData("أنشئ تطبيق ويب لإدارة المهام")]
    public void An_arabic_request_for_work_is_built_not_answered(string request) =>
        Assert.Equal(RequestKind.Build, RequestClassifier.Classify(request).Kind);

    [Theory]
    [InlineData("ايه الفرق بين react و vue")]
    [InlineData("ازاي اعمل موقع؟")]
    [InlineData("اشرح لي المشروع ده")]
    [InlineData("هل الكود ده فيه مشاكل؟")]
    public void An_arabic_question_is_answered(string request) =>
        Assert.Equal(RequestKind.Question, RequestClassifier.Classify(request).Kind);

    /// <summary>
    /// Regression: "افتحلي يوتيوب وشغلي قران ..." matched the Arabic "run" verb, was classed as a change to project files, went to the
    /// planner (which has no hands) and came back as "I can provide a link". Opening or playing a named site is the agent's own work in T-Rex.
    /// </summary>
    [Theory]
    [InlineData("افتحلي يوتيوب وشغلي قران صوره الضحى بصوت احمد نعينع")]
    [InlineData("شغلي اغنية على يوتيوب")]
    public void An_arabic_request_to_open_or_play_a_site_is_not_a_project_change(string request)
    {
        var intent = RequestClassifier.Classify(request);
        Assert.NotEqual(RequestKind.Build, intent.Kind);
        Assert.False(intent.Has(NeededCapability.EditProject));
    }

    /// <summary>Building something that only mentions a site still builds it.</summary>
    [Theory]
    [InlineData("اعملي موقع زي يوتيوب")]
    [InlineData("اعملي تطبيق فيديو بسيط")]
    public void An_arabic_request_to_build_a_site_like_another_is_still_built(string request) =>
        Assert.Equal(RequestKind.Build, RequestClassifier.Classify(request).Kind);

    /// <summary>
    /// Regression, in any language: the planner has no tools. A work request it answers COMPLETE with no task was talked about, not done
    /// ("I can give you a link"). The same agent must then run once more with its tools, and its answer is the result.
    /// </summary>
    [Fact]
    public async Task A_work_request_the_planner_only_talked_about_is_done_by_the_agent_with_its_tools()
    {
        using var box = new Sandbox("empty-plan-hands");
        var calls = 0;
        var agent = FixtureAdapter.Member(box.Platform, "leader", true, run: invocation =>
        {
            calls++;
            return invocation.Prompt.Contains("Return ONLY JSON", StringComparison.Ordinal)
                ? Ok("""{"goal_status":"COMPLETE","reason":"I can provide a link.","verification":"Link provided","tasks":[]}""")
                : Ok("Opened it.");
        });
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "fix the login page", Leader = agent, Members = [agent],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), ChosenMode = ChatMode.Auto,
        }, new AgentRegistry(box.Platform, [agent.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        Assert.Equal(2, calls);
        Assert.Contains(session.Messages, message => message.Type == MessageType.Result && message.Text.Contains("Opened it."));
        Assert.DoesNotContain(session.Messages, message => message.Text.Contains("I can provide a link."));
    }

    /// <summary>A direct answer has no plan, so the library goes with it as optional help instead of nothing at all.</summary>
    [Fact]
    public async Task A_direct_answer_carries_the_library_as_optional_help()
    {
        using var box = new Sandbox("library-direct");
        var responder = FixtureAdapter.Member(box.Platform, "leader", true, run: _ => Ok("Here is the answer."));
        var candidates = CapabilityCandidateSet.Build([
            new(CapabilityKind.Skill, VideoSkill.Id, VideoSkill.Name, VideoSkill.Description),
            new(CapabilityKind.Tool, "gmail-mcp", "Gmail", "Reads and drafts mail")]);
        await new RequestEngine(new()
        {
            Project = box.Project, Request = "What are my latest unread emails?", Leader = responder, Members = [responder],
            Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            CandidateCapabilities = candidates, CandidateSkills = [VideoSkill], CandidateMcpServers = [MailServer],
        }, new AgentRegistry(box.Platform, [responder.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        var call = Assert.Single(((FixtureAdapter)responder.Adapter).Invocations);
        Assert.Contains(call.McpServers, server => server.SkillId == "gmail-mcp");
        var skill = Assert.Single(call.Skills, item => item.Id == "video-skill");
        Assert.False(skill.Assigned);
    }

    /// <summary>
    /// Regression: OpenCode's free routes drop the provider connection now and then and report it as a structured error whose message is
    /// just "Transport". T-Rex did not know the word, so it tried one backup model and ended the request as failed. It is a dropped
    /// connection, so the engine now waits it out and reconnects on the same agent.
    /// </summary>
    [Theory]
    [InlineData("\nTransport")]
    [InlineData("TypeError: fetch failed")]
    [InlineData("Error: socket hang up")]
    public void A_dropped_provider_connection_is_a_transport_interruption(string evidence) =>
        Assert.True(ProviderConnectionStatus.RequiresExplicitContinuation(ProviderConnectionStatus.FromTransportError(evidence)));

    /// <summary>
    /// End to end for one step that the planner gave both a skill and a connected tool: both are in the worker's real invocation, and the
    /// skill is in the stdin text a CLI agent (Claude Code, Codex, Gemini, OpenCode) is started with, marked as chosen for this step.
    /// </summary>
    [Fact]
    public async Task A_step_given_a_skill_and_a_tool_starts_its_agent_with_both()
    {
        using var box = new Sandbox("library-both");
        var (_, worker) = await RunAsync(box,
            """{"goal_status":"CONTINUE","reason":"One step.","tasks":[{"id":"site","title":"Build and announce the site","objective":"Build the site and email the link","executor":"worker","difficulty":"moderate","dependencies":[],"affected_files":["index.html"],"capabilities":["video-skill","gmail-mcp"],"capability_reason":"a promo clip and an email"}]}""");
        var call = Assert.Single(worker.Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nBuild and announce the site"));
        Assert.Contains(call.Skills, skill => skill.Id == "video-skill" && skill.Assigned);
        Assert.Contains(call.McpServers, server => server.SkillId == "gmail-mcp");
        var stdin = CliAgentAdapter.WithSkills(call.Prompt, call.Skills);
        Assert.Contains("SKILLS CHOSEN FOR THIS TASK", stdin);
        Assert.Contains("Video Skill", stdin);
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Video Skill (skill), Gmail (connected tool)", call.Prompt);
    }

    /// <summary>
    /// Regression: the skills that fit a website (frontend-design, web-design-guidelines and the like) were in T-Rex's catalog but not
    /// installed, and the planner saw installed skills only, so it picked none. Catalog skills are now candidates too: chosen, the user is
    /// asked once, T-Rex installs it, and the step's agent gets it as chosen.
    /// </summary>
    [Fact]
    public async Task A_catalog_skill_the_planner_chooses_is_installed_and_reaches_the_step()
    {
        using var box = new Sandbox("library-catalog-install");
        var installs = new List<string>();
        var design = new SkillContext("frontend-design", "Frontend Design", "Distinctive, production-grade web interfaces", "folder-design", "Design instructions");
        var leader = FixtureAdapter.Member(box.Platform, "leader", true, run: invocation => Ok(invocation.Prompt.Contains("TASK RESULTS:\n[{") ? Done
            : """{"goal_status":"CONTINUE","reason":"One step.","tasks":[{"id":"site","title":"Build the site","objective":"Build the flower shop site","executor":"worker","difficulty":"moderate","dependencies":[],"affected_files":[],"capabilities":["frontend-design"],"capability_reason":"a polished storefront"}]}"""));
        var worker = FixtureAdapter.Member(box.Platform, "worker", true, run: _ => Ok("""{"result":"Built the page following frontend-design."}"""));
        var host = new ScriptedHost(ApprovalDecision.Allow);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "Build a flower shop website.", Leader = leader, Members = [leader, worker],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            CandidateCapabilities = CapabilityCandidateSet.Build([new(CapabilityKind.Skill, "frontend-design", "Frontend Design", "Web interfaces (Not installed yet: T-Rex installs it if chosen.)")]),
            CandidatesToInstall = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "frontend-design" },
            InstallCandidateSkill = (id, _) => { installs.Add(id); return Task.FromResult<CandidateInstall?>(new(design, null)); },
        }, new AgentRegistry(box.Platform, [leader.Adapter, worker.Adapter]), host, new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        Assert.Equal(["frontend-design"], installs);
        Assert.Contains(host.ApprovalList, request => request.Title == "Install Frontend Design for this request?");
        var call = Assert.Single(((FixtureAdapter)worker.Adapter).Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:\nBuild the site"));
        var skill = Assert.Single(call.Skills, item => item.Id == "frontend-design");
        Assert.True(skill.Assigned);
        Assert.Contains("CAPABILITIES CHOSEN FOR THIS STEP: Frontend Design (skill)", call.Prompt);
        // The reply names the skill, so the record says it was used.
        Assert.True(Assert.Single(session.SkillDelivery, entry => entry.Skill == "frontend-design").Used);
        Assert.Contains(session.Timeline, entry => entry.Text == "worker used the skill Frontend Design in #1.");
    }

    [Fact]
    public void Installable_catalog_skills_leave_out_installed_explicit_and_account_ones()
    {
        var source = new SkillSource();
        var catalog = new[]
        {
            new SkillManifest { Id = "frontend-design", Name = "Frontend Design", Kind = SkillKind.Instructions, Source = source },
            new SkillManifest { Id = "installed-one", Name = "Installed", Kind = SkillKind.Instructions, Source = source },
            new SkillManifest { Id = "slash-only", Name = "Slash", Kind = SkillKind.Instructions, Source = source, ExplicitInvocationOnly = true, InvocationCommand = "/slash" },
            new SkillManifest { Id = "no-source", Name = "No source", Kind = SkillKind.Instructions },
            new SkillManifest { Id = "mac-only", Name = "Mac", Kind = SkillKind.Instructions, Source = source, SupportedPlatforms = ["macos"] },
        };
        var result = SkillSelection.InstallableFromCatalog(catalog, [Installed("installed-one")], "windows");
        Assert.Equal(["frontend-design"], result.Select(item => item.Id));
        Assert.Contains("Not installed yet", SkillSelection.DescribeCatalog(catalog[0]).Description);

        var tools = new[]
        {
            new SkillManifest { Id = "hosted-open", Name = "Open", Kind = SkillKind.Mcp, Mcp = new() { Transport = "http", Url = "https://example.test/mcp" } },
            new SkillManifest { Id = "hosted-keyed", Name = "Keyed", Kind = SkillKind.Mcp, Mcp = new() { Transport = "http", Url = "https://example.test/mcp", SecretEnv = ["KEY"] } },
            new SkillManifest { Id = "local-program", Name = "Local", Kind = SkillKind.Mcp, Mcp = new() { Transport = "stdio" } },
        };
        Assert.Empty(SkillSelection.InstallableFromCatalog(tools, [], "windows"));
        Assert.Equal(["hosted-open"], SkillSelection.InstallableFromCatalog(tools, [], "windows", hostedTools: true).Select(item => item.Id));
    }

    /// <summary>
    /// Regression: after OpenCode dropped its connection on step 2, T-Rex marked it unavailable and step 3 was "Not started" because no other
    /// agent could take it. The engine now waits for the same agent to answer its health check and runs the step.
    /// </summary>
    [Fact]
    public async Task A_step_waits_for_its_only_agent_to_come_back_instead_of_not_starting()
    {
        using var box = new Sandbox("library-agent-recovers");
        AgentRegistry? registry = null;
        TeamMember? worker = null;
        var leader = FixtureAdapter.Member(box.Platform, "leader", canWrite: false, run: invocation =>
        {
            if (invocation.Prompt.Contains("TASK RESULTS:\n[{")) return Ok(Done);
            // The worker drops its connection while the plan is made, as OpenCode did between two steps of the user's run.
            registry!.RegisterResult(worker!.Id, success: false, reason: "ECONNRESET", immediate: true);
            return Ok("""{"goal_status":"CONTINUE","reason":"One step.","tasks":[{"id":"site","title":"Build the site","objective":"Build it","executor":"worker","difficulty":"moderate","dependencies":[],"affected_files":["index.html"]}]}""");
        });
        worker = FixtureAdapter.Member(box.Platform, "worker", canWrite: true, run: _ => { File.WriteAllText(Path.Combine(box.Project, "index.html"), "<html></html>"); return Ok("""{"result":"done"}"""); });
        registry = new AgentRegistry(box.Platform, [leader.Adapter, worker.Adapter]);
        var session = await new RequestEngine(new()
        {
            Project = box.Project, Request = "Build the site.", Leader = leader, Members = [leader, worker],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AllowCommands = false, AskBeforeWrites = false,
            AutomaticRecovery = true, TransportRecoveryAttempts = 3, TransportRecoveryDelay = TimeSpan.FromMilliseconds(1), MaximumAutomaticHandoffs = 3,
        }, registry, new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions)).RunAsync(default);
        var timeline = string.Join("\n", session.Timeline.Select(entry => entry.Kind + ": " + entry.Text));
        Assert.True(session.Timeline.Any(entry => entry.Text.Contains("worker is back")), timeline);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.StartsWith("Not started", StringComparison.Ordinal));
        Assert.Single(((FixtureAdapter)worker.Adapter).Invocations, invocation => invocation.Prompt.Contains("YOUR ASSIGNMENT:"));
    }

    [Theory]
    [InlineData("اعملي صفحة HTML واحدة فيها عداد", "Arabic")]
    [InlineData("Build a counter page", "")]
    [InlineData("Faça uma página com contador", "")]
    [InlineData("сделай страницу", "Cyrillic script")]
    [InlineData("カウンターのページを作って", "Japanese")]
    [InlineData("12345", "")]
    public void The_request_language_is_named_only_for_a_script_a_model_can_misread(string request, string expected) =>
        Assert.Equal(expected, RequestLanguage.Of(request));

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
