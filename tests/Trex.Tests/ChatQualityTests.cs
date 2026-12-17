using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>T-Rex 2.5: simple chat stays simple, agents fall back, and skills follow the task and the user.</summary>
public class ChatQualityTests
{
    private static async Task<Session> Chat(Sandbox sandbox, string request, string leader, string[] agents, Action<TrexCore>? configure = null, bool projectless = false)
    {
        var core = sandbox.Core();
        core.Settings.Leader = leader;
        configure?.Invoke(core);
        var profile = projectless ? new ProjectProfile { Path = sandbox.Project, Name = "Chat", AllowWrites = false } : core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: agents);
        var engine = core.CreateRequest(sandbox.Project, request, new ScriptedHost(), members, profile, [], [], mode: ChatMode.Auto, projectless: projectless);
        return await engine.RunAsync(CancellationToken.None);
    }

    // ------------------------------------------------------------ fallback

    [Fact]
    public async Task Hi_is_answered_by_another_agent_when_the_first_one_fails()
    {
        using var sandbox = new Sandbox("chat-fallback");
        sandbox.Mode("agy", "no-result");
        // Greetings go to the agent measured fastest; here that is Antigravity, so its failure is what triggers the fallback.
        var session = await Chat(sandbox, "hi", "antigravity", ["antigravity", "codex"], core => core.Registry.RecordReplySeconds("antigravity", 1));
        Assert.Equal(SessionStatus.CompleteWithFallback, session.Status);
        Assert.Equal("chat", session.Mode);
        Assert.Contains(session.Messages, message => message.Type == MessageType.Result && message.From == "Codex");
        Assert.Equal("Codex", session.Leader);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Fallback);
        // The switch is quiet: no system message in the conversation.
        Assert.DoesNotContain(session.Messages, message => message.Type == MessageType.System);
        Assert.Equal(["agy", "agy", "codex"], sandbox.FakeLog().Select(line => line.Split('|')[0]));
    }

    [Fact]
    public async Task Chat_tries_every_ready_agent_before_it_fails()
    {
        using var sandbox = new Sandbox("chat-fallback-all");
        sandbox.Mode("agy", "no-result");
        sandbox.Mode("codex", "fail-start");
        var session = await Chat(sandbox, "hello", "antigravity", ["antigravity", "codex", "opencode"], core => core.Registry.RecordReplySeconds("antigravity", 1));
        Assert.Equal(SessionStatus.CompleteWithFallback, session.Status);
        Assert.Contains(session.Messages, message => message.Type == MessageType.Result && message.From == "OpenCode");
    }

    [Fact]
    public async Task Chat_fails_only_when_every_agent_fails_and_offers_agent_fixes()
    {
        using var sandbox = new Sandbox("chat-all-fail");
        sandbox.Mode("agy", "no-result");
        sandbox.Mode("codex", "no-result");
        var session = await Chat(sandbox, "hi", "antigravity", ["antigravity", "codex"]);
        Assert.Contains(session.Status, new[] { SessionStatus.Failed, SessionStatus.StartFailed });
        var labels = session.Outcome!.Recovery.Select(option => option.Label).ToList();
        Assert.Equal("Retry", labels[0]);
        Assert.Contains("Use another agent", labels);
        Assert.Contains("Check agents", labels);
        Assert.DoesNotContain("Try another tool", labels);
        Assert.DoesNotContain(labels, label => label.Contains("tool", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_agent_that_just_failed_is_not_asked_first_again()
    {
        using var sandbox = new Sandbox("chat-recent-failure");
        var session = await Chat(sandbox, "hi", "antigravity", ["antigravity", "codex"], core => core.Registry.RegisterResult("antigravity", false, "exited"));
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal("codex", Assert.Single(sandbox.FakeLog()).Split('|')[0]);
    }

    [Fact]
    public async Task Chat_works_without_a_project()
    {
        using var sandbox = new Sandbox("chat-projectless");
        var session = await Chat(sandbox, "hi", "codex", ["codex"], projectless: true);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.True(session.Projectless);
        Assert.Empty(session.Changes);
        Assert.Contains("|direct|", Assert.Single(sandbox.FakeLog()));
    }

    [Fact]
    public async Task Broken_optional_connection_does_not_break_a_healthy_chat()
    {
        using var sandbox = new Sandbox("optional-connection-failure");
        var prompts = Path.Combine(sandbox.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var broken = new McpServerSpec("Optional research", "missing-trex-mcp-server", [], new Dictionary<string, string>());
        var session = await core.CreateRequest(sandbox.Project, "hi", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]),
            profile, [], [broken], mode: ChatMode.Auto).RunAsync(CancellationToken.None);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Contains(Directory.GetFiles(prompts).Select(File.ReadAllText), prompt => prompt.Contains("T-Rex CONNECTIONS UNAVAILABLE THIS TURN"));
    }

    [Fact]
    public void Workspace_mcp_follows_saved_conversation_turns_but_not_clones()
    {
        using var sandbox = new Sandbox("workspace-mcp-follow-up");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var initial = core.CreateRequest(sandbox.Project, "Use T-Rex workspace MCP to inspect the project.", new ScriptedHost(),
            members, profile, [], [], mode: ChatMode.Ask).Session;
        Assert.True(initial.UsesWorkspaceMcp);
        initial.UsesWorkspaceMcp = false; // Legacy session saved before the route was stored explicitly.
        core.Sessions.Save(initial);

        var followUp = Follow(initial.Id);
        Assert.True(followUp.UsesWorkspaceMcp);
        core.Sessions.Save(followUp);
        Assert.True(Follow(followUp.Id).UsesWorkspaceMcp);
        Assert.False(Follow(initial.Id, initial.Id).UsesWorkspaceMcp);

        Session Follow(string previous, string clone = "") => core.CreateRequest(sandbox.Project, "Check the result.", new ScriptedHost(),
            members, profile, [], [], continuedFrom: previous, clonedFrom: clone, mode: ChatMode.Ask).Session;
    }

    [Fact]
    public async Task Direct_chat_can_read_a_connected_current_document()
    {
        using var sandbox = new Sandbox("chat-resource");
        sandbox.Mode("agy", "resource-read");
        var core = sandbox.Core();
        core.Settings.Leader = "antigravity";
        var skill = core.Skills.AddMcpServer("Current document", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>());
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var active = core.Skills.ForRequest(null, [skill.Id]);
        var engine = core.CreateRequest(sandbox.Project, "hi", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["antigravity"]), profile,
            active.Instructions, active.McpServers.Concat(active.NeedApproval.Select(pair => core.Skills.SpecFor(pair.Item1)!)).ToList(),
            mode: ChatMode.Auto);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Contains("Connected document contents", session.Outcome!.Reason);
    }

    [Fact]
    public async Task One_agent_handles_consecutive_requests_after_a_transient_process_failure()
    {
        using var sandbox = new Sandbox("agent-recovery-requests");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        async Task<Session> Send(string request) => await core.CreateRequest(sandbox.Project, request, new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], mode: ChatMode.Auto).RunAsync(CancellationToken.None);

        Assert.Equal(SessionStatus.Complete, (await Send("hi")).Status);
        sandbox.Mode("codex", "fail-start");
        Assert.Contains((await Send("hi again")).Status, new[] { SessionStatus.Failed, SessionStatus.StartFailed });
        sandbox.Mode("codex", "ok");
        Assert.Equal(SessionStatus.Complete, (await Send("hi after restart")).Status);
        Assert.Equal(SessionStatus.Complete, (await Send("one more request")).Status);
        Assert.True(core.Registry.Health("codex").Healthy);
    }

    [Fact]
    public void Recovery_labels_name_agents_for_agent_problems()
    {
        Assert.Equal("Use another agent", new MissingCapability(NeededCapability.None, "", "", RecoveryKind.TryAnotherAgent).FixLabel);
        Assert.Equal("Check agents", new MissingCapability(NeededCapability.None, "", "", RecoveryKind.OpenAgents).FixLabel);
        Assert.Equal("Enable browser", new MissingCapability(NeededCapability.Browser, "", "", RecoveryKind.EnableBrowser).FixLabel);
        Assert.Equal("Connect required tool", new MissingCapability(NeededCapability.Browser, "", "", RecoveryKind.ConnectTool).FixLabel);
    }

    [Fact]
    public async Task Browser_work_the_planner_could_not_do_goes_to_an_agent_with_a_browser()
    {
        using var sandbox = new Sandbox("planner-browser");
        sandbox.LeaderPlans(
            """{"goal_status":"BLOCKED","reason":"I read index.html, but the browser blocked access to the local page because permission was declined.","tasks":[]}""",
            """{"goal_status":"COMPLETE","reason":"The page shows 2.","verification":"Clicked twice in the browser.","tasks":[]}""");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.Browser | NeededCapability.LocalWeb | NeededCapability.EditProject, "test") { Prefers = NeededCapability.ComputerControl };
        var playwright = new ToolServer("playwright-mcp", "Browser (Playwright MCP)", ToolServerKind.Browser, true,
            new Trex.Core.Agents.McpServerSpec("playwright_mcp", "npx", ["-y", "playwright-mcp"], new Dictionary<string, string>(), SkillId: "playwright-mcp"));
        var capabilities = CapabilityRouting.Plan(intent, members, new PermissionSettings(), [playwright], windows: true);
        var engine = core.CreateRequest(sandbox.Project, "open the counter page in a browser and click Add one twice", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Auto, capabilities: capabilities, intentOverride: intent);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Contains(session.Status, new[] { SessionStatus.Complete, SessionStatus.CompleteWithFallback });
        Assert.Single(session.Tasks);
        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Fallback && entry.Text.Contains("could not use a browser while planning"));
    }

    // --------------------------------------------------------------- skills

    private static List<InstalledSkill> Installed(TrexCore core, params string[] ids)
    {
        var catalog = core.Skills.Catalog().Skills;
        return ids.Select(id => new InstalledSkill { Id = id, Manifest = catalog.Single(skill => skill.Id == id), Enabled = true }).ToList();
    }

    private static IReadOnlyList<string> Resolve(IReadOnlyList<InstalledSkill> installed, string request, Dictionary<string, bool>? overrides = null) =>
        SkillSelection.Resolve(installed, request, overrides);

    [Fact]
    public void Wording_never_selects_a_skill_so_nothing_is_supplied_without_a_choice()
    {
        using var sandbox = new Sandbox("skills-hi");
        var installed = Installed(sandbox.Core(), "systematic-debugging", "requesting-code-review", "test-driven-development", "pdf-documents");
        foreach (var request in new[] { "hi", "what can you do?", "fix this bug in the login form", "review this code before I merge it", "summarize report.pdf" })
            Assert.Empty(Resolve(installed, request));
    }

    [Fact]
    public void Every_enabled_skill_is_a_candidate_for_the_planner_whatever_the_request_says()
    {
        using var sandbox = new Sandbox("skills-task");
        var installed = Installed(sandbox.Core(), "systematic-debugging", "requesting-code-review", "pdf-documents");
        Assert.Equal(["systematic-debugging", "requesting-code-review", "pdf-documents"], SkillSelection.Candidates(installed, null, null).Select(skill => skill.Id));
    }

    [Fact]
    public void Team_pins_are_suggestions_not_a_limit_and_not_a_selection()
    {
        using var sandbox = new Sandbox("skills-team");
        var installed = Installed(sandbox.Core(), "systematic-debugging", "pdf-documents");
        Assert.Equal(["systematic-debugging", "pdf-documents"], SkillSelection.Candidates(installed, null, null).Select(skill => skill.Id));
        Assert.Equal(["systematic-debugging"], SkillSelection.Suggestions(["systematic-debugging"]));
        Assert.Empty(Resolve(installed, "extract the tables from invoice.pdf"));
    }

    [Fact]
    public void A_skill_the_user_turned_off_is_not_added_by_an_override()
    {
        // Work order item 105: this test asserted that an override adds a skill turned off in Skills, which is the defect.
        using var sandbox = new Sandbox("skills-add");
        var installed = Installed(sandbox.Core(), "caveman", "systematic-debugging");
        installed[0].Enabled = false;
        Assert.DoesNotContain(installed[0], SkillSelection.Candidates(installed, null, null));
        Assert.DoesNotContain("caveman", Resolve(installed, "hi", overrides: new() { ["caveman"] = true }));
        Assert.Contains("systematic-debugging", Resolve(installed, "hi", overrides: new() { ["systematic-debugging"] = true }));
    }

    [Fact]
    public void An_explicit_skill_choice_survives_a_change_of_message_and_team()
    {
        using var sandbox = new Sandbox("skills-persistent-choice");
        var installed = Installed(sandbox.Core(), "systematic-debugging", "pdf-documents");
        var chosen = new Dictionary<string, bool> { ["systematic-debugging"] = true };
        Assert.Contains("systematic-debugging", Resolve(installed, "fix the crash", overrides: chosen));
        Assert.Contains("systematic-debugging", Resolve(installed, "hi", overrides: chosen));
        chosen["systematic-debugging"] = false;
        Assert.DoesNotContain("systematic-debugging", Resolve(installed, "fix the crash", overrides: chosen));
    }

    [Fact]
    public void A_skill_the_user_removes_stays_removed_from_the_candidates()
    {
        using var sandbox = new Sandbox("skills-remove");
        var installed = Installed(sandbox.Core(), "systematic-debugging", "test-driven-development");
        var removed = new Dictionary<string, bool> { ["systematic-debugging"] = false };
        var candidates = SkillSelection.Candidates(installed, null, removed).Select(skill => skill.Id).ToList();
        Assert.DoesNotContain("systematic-debugging", candidates);
        Assert.Contains("test-driven-development", candidates);
    }

    // ------------------------------------------------------------ workspace

    [Theory]
    [InlineData("Running \"C:\\\\Windows\\\\System32\\\\WindowsPowerShell\\\\v1.0\\\\powershell.exe\" -Command 'git log --oneline -3'", "git log --oneline -3", "git log")]
    [InlineData("Running /bin/bash -lc 'npm test'", "npm test", "npm test")]
    [InlineData("Running node --version", "node --version", "node")]
    public void Agent_commands_show_as_typed(string raw, string display, string title)
    {
        Assert.Equal(display, CommandText.Display(raw));
        Assert.Equal(title, CommandText.Title(raw));
    }

    [Fact]
    public void A_file_rewritten_with_the_same_text_is_not_a_change()
    {
        using var sandbox = new Sandbox("same-text");
        var file = Path.Combine(sandbox.Project, "same.txt");
        File.WriteAllText(file, "one\ntwo\n");
        var before = Trex.Core.Projects.ProjectScanner.List(sandbox.Project);
        var baseline = Trex.Core.Projects.TextBaseline.Capture(sandbox.Project, before);
        File.WriteAllText(file, "one\ntwo\n");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Empty(baseline.Describe(Trex.Core.Projects.ProjectScanner.Diff(before, Trex.Core.Projects.ProjectScanner.List(sandbox.Project))));
    }

    [Fact]
    public void Workspace_surfaces_appear_only_when_there_is_something_to_show()
    {
        Assert.Empty(WorkspaceSurfaces.Visible(null, running: false, 0, 0, false, 0));
        var chat = new Session { Mode = "chat" };
        Assert.Empty(WorkspaceSurfaces.Visible(chat, running: true, 0, 0, false, 0));
        var build = new Session { Mode = "build" };
        Assert.Equal([WorkspaceSurface.Changes], WorkspaceSurfaces.Visible(build, running: true, 0, 0, false, 0).Select(item => item.Surface));
        build.Changes.Add(new FileChange { Path = "a.txt", Kind = "added" });
        build.Changes.Add(new FileChange { Path = "b.txt", Kind = "modified" });
        var visible = WorkspaceSurfaces.Visible(build, running: false, browserPages: 1, commands: 2, previewOpen: false, files: 0);
        Assert.Equal([(WorkspaceSurface.Changes, 2), (WorkspaceSurface.Browser, 1), (WorkspaceSurface.Terminal, 2)], visible.Select(item => (item.Surface, item.Count)));
    }
}
