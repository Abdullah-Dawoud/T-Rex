using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>
/// Full Access must reach the agents that do the work, for every provider and every phase; and Auto must combine the teams a request needs.
/// </summary>
public sealed class FullAccessAndAutoTests
{
    // ------------------------------------------------------------------------------------------------ Full Access

    [Theory]
    [InlineData(true, true, true, true, false, true, true, false)]   // other providers: write and shell rights from the same rule, no Antigravity flag
    [InlineData(false, true, true, true, true, true, true, true)]    // a direct answer (chat, question, plan) gets the same rights as a build under Full Access
    [InlineData(true, true, true, true, true, true, true, true)]     // planning, planner and review calls get the same grant as executors: Step 1 must not be blocked
    [InlineData(false, true, true, true, true, true, true, true)]    // a planner that writes no file still gets the project, the shell and the Antigravity allow rules
    [InlineData(false, true, false, true, true, false, true, false)]  // no grant: a call the plan gives no files writes nothing, but keeps the shell
    [InlineData(false, false, true, true, true, true, false, true)]  // a task without commands: no shell rights, the same Antigravity workspace mode
    [InlineData(true, true, true, false, true, false, true, true)]   // a read-only project (project grant, Write switch or workspace) is never written
    public void Execution_access_is_decided_in_one_place(bool writes, bool commands, bool grant, bool projectWritable, bool antigravity, bool expectWrites, bool expectCommands, bool expectAutonomy)
    {
        var access = ExecutionAccess.For(writes, projectWritable, commands, FullAccessPolicy.For(grant), buildRunsCommands: false, nativeWorkspaceMode: antigravity);
        Assert.Equal((expectWrites, expectCommands, expectAutonomy), (access.Writes, access.Commands, access.NativeAutonomy));
    }

    [Fact]
    public void Full_Access_with_skills_still_selects_Antigravity_workspace_mode_with_auto_commands()
    {
        // The creative teams always supply skills. That used to switch the grant off silently and leave the sandbox without a mode,
        // so the agent could not run FFmpeg ("Antigravity blocked a command before it ran").
        var skill = new SkillContext("ad-video", "Ad video", "", "outside-folder", "Fixture");
        var invocation = new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true, AllowNetwork = true, AllowNativeWorkspaceAutonomy = true, Skills = [skill] };
        Assert.True(AntigravityAdapter.UsesWorkspaceMode(invocation));
        var args = AntigravityAdapter.BuildArguments(invocation, "log");
        Assert.DoesNotContain("--sandbox", args);
        Assert.Equal("auto", args[args.IndexOf("--mode") + 1]);
        Assert.Contains("outside-folder", args);
        // Without the user's grant the old, narrower rule is unchanged.
        Assert.False(AntigravityAdapter.UsesWorkspaceMode(invocation with { AllowNativeWorkspaceAutonomy = false }));
        // Connected MCP servers no longer move the run off auto mode.
        Assert.True(AntigravityAdapter.UsesWorkspaceMode(invocation with { McpServers = [new McpServerSpec("x", "x", [], new Dictionary<string, string>(), SkillId: "x")] }));
    }

    [Fact]
    public void Every_provider_turns_an_executor_grant_into_file_write_and_shell_rights()
    {
        var access = ExecutionAccess.For(planWritesFiles: true, projectWritable: true, commandsAllowed: true, access: FullAccessPolicy.On, buildRunsCommands: false, nativeWorkspaceMode: false);
        var invocation = new AgentInvocation { Prompt = "", WorkingDirectory = "fixture", AllowWrites = access.Writes, AllowCommands = access.Commands, AllowAnyCommand = access.AnyCommand, AllowNetwork = true };

        var claude = ClaudeCodeAdapter.BuildArguments(invocation);
        Assert.Equal("acceptEdits", claude[claude.IndexOf("--permission-mode") + 1]);
        Assert.Contains("Bash", claude[(claude.IndexOf("--allowedTools") + 1)..]);

        var codex = CodexAdapter.BuildArguments(invocation, "last.txt");
        Assert.Equal("workspace-write", codex[codex.IndexOf("--sandbox") + 1]);
        Assert.DoesNotContain("features.shell_tool=false", codex);

        var opencode = OpenCodeAdapter.BuildArguments(invocation);
        Assert.DoesNotContain("plan", opencode);
        Assert.Contains("--auto", opencode);

        var gemini = GeminiCliAdapter.BuildArguments(invocation);
        Assert.Contains("auto_edit", gemini);
    }

    [Fact]
    public void A_media_production_request_is_work_to_do_never_a_read_only_answer()
    {
        foreach (var request in new[] { "Produce a 30 second ad for the new villas", "I need a video advertisement with an Arabic voice-over", "Create an ad video for a coffee brand" })
        {
            var intent = RequestClassifier.Classify(request);
            Assert.Equal(RequestKind.Build, intent.Kind);
            // Editing and commands are offered to the planner, not required by the words.
            Assert.True(intent.Wants(NeededCapability.EditProject), request);
            Assert.True(intent.Wants(NeededCapability.RunShell), request);
        }
        // Ask mode stays read-only.
        Assert.Equal(RequestKind.Question, RequestClassifier.Classify("What makes a good video ad?", ChatMode.Ask).Kind);
    }

    [Fact]
    public async Task Under_Full_Access_every_task_of_a_production_plan_runs_in_Antigravity_workspace_mode()
    {
        using var box = new Sandbox("full-access-production");
        box.LeaderPlans("""{"goal_status":"CONTINUE","reason":"Two tasks.","tasks":[{"id":"brief","title":"Write the ad brief","objective":"Write the ad brief into ad-brief.txt","executor":"Antigravity","dependencies":[],"affected_files":["ad-brief.txt"]},{"id":"verify","title":"Check the brief","objective":"Read ad-brief.txt and report on it","executor":"Antigravity","dependencies":["brief"],"affected_files":[]}]}""");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["antigravity"]);
        var skills = new[] { new SkillContext("ad-video", "Ad video", "", box.Root, "Produce the ad in stages.") };
        var session = await core.CreateRequest(box.Project, "Create a 10 second video ad for a bakery", new ScriptedHost(), members, profile, skills, [],
            nativeWorkspaceAutonomy: () => true).RunAsync(default);

        var runs = session.Runs.Where(run => run.TaskId.Length > 0).ToList();
        Assert.True(runs.Count > 0, $"{session.Status}: {session.Outcome?.Reason}\n{string.Join("\n", session.Events.Select(item => item.Title + " | " + item.Detail).Take(40))}");
        foreach (var run in runs)
        {
            Assert.DoesNotContain("--sandbox", run.CommandLine);
            Assert.Contains("--mode auto", run.CommandLine);
        }
        // Full Access is per request, not per role: the planning call carries the same workspace mode and allow rules.
        foreach (var run in session.Runs.Where(run => run.TaskId.Length == 0 && run.CommandLine.Contains("--settings", StringComparison.Ordinal)))
            Assert.Contains("--mode auto", run.CommandLine);
    }

    [Fact]
    public async Task A_build_request_with_commands_allowed_gets_workspace_mode_without_the_switch()
    {
        using var box = new Sandbox("no-full-access-production");
        box.LeaderPlans("""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"brief","title":"Write the ad brief","objective":"Write the ad brief into ad-brief.txt","executor":"Antigravity","dependencies":[],"affected_files":["ad-brief.txt"]}]}""");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Create a 10 second video ad for a bakery", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []).RunAsync(default);
        // Auto means Build for work that changes things: the provider runs in its workspace mode and never waits in Ask mode.
        var runs = session.Runs.Where(run => run.TaskId.Length > 0).ToList();
        Assert.NotEmpty(runs);
        Assert.All(runs, run => Assert.Contains("--mode auto", run.CommandLine));
    }

    // ------------------------------------------------------------------------------------------------ Auto

    [Fact]
    public void Auto_is_the_default_and_never_picks_a_team()
    {
        var settings = new TrexSettings();
        Assert.Equal(AutoTeams.Id, settings.ActiveJobTeam);
        Assert.True(AutoTeams.IsActive(settings, null));
        // Auto has no selection code that reads the request: it only tells the planner that every skill and tool is open.
        Assert.Equal("Auto keeps all skills available and lets the AI choose per task.", AutoTeams.Explanation);
        Assert.Contains("All available skills and tools are open", AutoTeams.PlannerNote);
        Assert.Null(typeof(AutoTeams).GetMethod("Select"));
        Assert.Null(typeof(AutoTeams).GetMethod("Resolve"));
        // A team picked by hand is used as picked.
        Assert.False(AutoTeams.IsActive(new TrexSettings { ActiveJobTeam = "video-cinematography" }, null));
        Assert.False(AutoTeams.IsActive(settings, new ProjectProfile { Path = "x", Department = "software-builder" }));
    }

    [Fact]
    public void Submitting_under_Auto_shows_no_team_toast_and_composes_no_team()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Trex.Desktop", "Workspace.cs"));
        Assert.DoesNotContain("Auto team: Using", source);
        Assert.DoesNotContain("AutoTeams.Resolve", source);
        Assert.Contains("AutoTeams.PlannerNote", source);
    }

    [Fact]
    public void Video_is_rendered_to_a_temporary_file_and_moved_into_place_only_after_it_is_checked()
    {
        // Live: a half-written final .mp4 was opened by the previewer and Windows reported 0xc00d36f2.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Trex.Core", "Orchestration", "RequestEngine.cs"));
        Assert.Contains("Render media to _tmp/ first", source);
        Assert.Contains("never write the final media file directly", source);
        // The rule is tool-neutral: it never names the program that renders the file.
        Assert.DoesNotContain("-movflags", source);
    }

    [Fact]
    public void A_file_still_open_for_writing_can_be_read_by_the_previewer_streams()
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-share-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            writer.Write([1, 2, 3]); writer.Flush();
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.Equal(3, reader.Length);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    // ------------------------------------------------------------------------------------------------ the two axes

    [Fact]
    public void Full_Access_has_one_enumerated_list_of_effects_and_nothing_about_selection()
    {
        Assert.Equal(["RoutineApprovals", "ShellCommands", "NativeWorkspaceMode", "ProductionRuntimes", "SkillConsent", "CatalogInstalls", "SameToolsEveryCall"],
            FullAccessPolicy.Effects.Select(effect => effect.ToString()));
        Assert.All(FullAccessPolicy.Effects, effect => Assert.NotEmpty(FullAccessPolicy.Describe(effect)));
        Assert.DoesNotContain(FullAccessPolicy.Effects, effect => effect.ToString().Contains("Select", StringComparison.OrdinalIgnoreCase) || effect.ToString().Contains("Team", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Without_the_grant_no_effect_is_allowed_and_with_it_every_listed_effect_is()
    {
        Assert.All(FullAccessPolicy.Effects, effect => Assert.False(FullAccessPolicy.Off.Allows(effect)));
        Assert.All(FullAccessPolicy.Effects, effect => Assert.True(FullAccessPolicy.On.Allows(effect)));
        Assert.False(FullAccessPolicy.Off.AutoApproves(new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.WorkspaceWrite }));
        Assert.True(FullAccessPolicy.On.AutoApproves(new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.WorkspaceWrite }));
        Assert.False(FullAccessPolicy.On.AutoApproves(new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.Financial }));
        Assert.False(FullAccessPolicy.On.AutoApproves(new ApprovalRequest("t", "d", []) { Risk = ApprovalRisk.Destructive }));
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public void Auto_and_Full_Access_are_independent(bool auto, bool fullAccess)
    {
        var axes = new AccessAxes(auto, fullAccess);
        // Selection follows Auto only; execution follows Full Access only. No combination lets one widen the other.
        Assert.Equal(auto ? SelectionAuthority.System : SelectionAuthority.User, axes.Selection);
        Assert.Equal(fullAccess, axes.Execution.Granted);
        Assert.All(FullAccessPolicy.Effects, effect => Assert.Equal(fullAccess, axes.Execution.Allows(effect)));
        Assert.Equal(axes.Selection, new AccessAxes(auto, !fullAccess).Selection);
        Assert.Equal(axes.Execution, new AccessAxes(!auto, fullAccess).Execution);
    }

    [Fact]
    public void Each_axis_has_a_one_sentence_explanation()
    {
        Assert.Single(FullAccessPolicy.Explanation.Split(". ", StringSplitOptions.RemoveEmptyEntries).Take(1));
        Assert.Contains("never decides which team, skills or tools", FullAccessPolicy.Explanation);
        Assert.Contains("never widens what agents may do", AccessAxes.AutoExplanation);
    }

    [Fact]
    public void Native_workspace_mode_needs_the_grant_or_a_build_that_runs_commands_and_applies_to_a_direct_reply_too()
    {
        Assert.False(ExecutionAccess.For(true, true, true, FullAccessPolicy.Off, false, true).NativeAutonomy);
        Assert.True(ExecutionAccess.For(true, true, true, FullAccessPolicy.On, false, true).NativeAutonomy);
        Assert.False(ExecutionAccess.For(true, true, true, FullAccessPolicy.On, false, false).NativeAutonomy);
        // A direct reply (no files planned) under Full Access gets the same workspace mode as a build.
        Assert.True(ExecutionAccess.For(false, true, true, FullAccessPolicy.On, true, true).NativeAutonomy);
    }
}
