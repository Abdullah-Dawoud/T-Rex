using System.Net;
using System.Text;
using Trex.Core.Agents;
using Trex.Core.Integrations;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Xunit;

namespace Trex.Tests;

public sealed class SubagentsAndLibraryTests
{
    private static AgentInvocation Invocation(bool enabled = true, int max = 0) =>
        new() { Prompt = "x", WorkingDirectory = ".", SubagentsEnabled = enabled, MaxSubagents = max };

    [Fact]
    public void Claude_never_gets_its_sub_agent_tool_denied()
    {
        Assert.DoesNotContain("--disallowedTools", ClaudeCodeAdapter.BuildArguments(Invocation()));
        var off = ClaudeCodeAdapter.BuildArguments(Invocation(enabled: false));
        Assert.DoesNotContain("--disallowedTools", off);
        Assert.DoesNotContain("Task", off);
        Assert.DoesNotContain("Agent", off);
        Assert.False(new ClaudeCodeAdapter(new ProcessRunner(PlatformFactory.Create(Path.GetTempPath())), PlatformFactory.Create(Path.GetTempPath())).Subagents.CanLimit);
    }

    [Fact]
    public void Codex_uses_its_own_documented_switches_for_disable_and_limit()
    {
        var normal = string.Join(' ', CodexAdapter.BuildArguments(Invocation(), "out.txt"));
        Assert.DoesNotContain("multi_agent", normal);
        Assert.DoesNotContain("max_threads", normal);
        Assert.Contains("features.multi_agent=false", string.Join(' ', CodexAdapter.BuildArguments(Invocation(enabled: false, max: 3), "out.txt")));
        var limited = string.Join(' ', CodexAdapter.BuildArguments(Invocation(max: 3), "out.txt"));
        Assert.Contains("agents.max_threads=3", limited);
        Assert.DoesNotContain("multi_agent=false", limited);
    }

    [Fact]
    public void Sub_agent_support_is_visible_through_the_adapter_interface_the_engine_and_ui_use()
    {
        var platform = PlatformFactory.Create(Path.GetTempPath());
        var runner = new ProcessRunner(platform);
        IAgentAdapter claude = new ClaudeCodeAdapter(runner, platform), codex = new CodexAdapter(runner, platform), opencode = new OpenCodeAdapter(runner, platform);
        // Work order item 120: Claude Code cannot honour an off switch without denying its Agent tool, so it no longer claims one.
        Assert.True(!claude.Subagents.CanDisable && claude.Subagents.CanChooseModel && !claude.Subagents.CanLimit && claude.SupportsSubagentModel);
        Assert.True(codex.Subagents.CanDisable && codex.Subagents.CanLimit && !codex.Subagents.CanChooseModel);
        Assert.True(opencode.Subagents.Native && !opencode.Subagents.CanDisable);
    }

    [Fact]
    public void Agents_without_a_documented_switch_report_no_control_instead_of_pretending()
    {
        var support = SubagentSupport.NotControllable;
        Assert.False(support.CanDisable || support.CanLimit || support.CanChooseModel || support.Native);
        Assert.Contains("no sub-agent setting", support.Control);
    }

    [Fact]
    public void Library_lists_the_original_15_the_creative_production_projects_and_the_program_an_mcp_entry_needs_with_verified_sources_and_real_teams()
    {
        // 30 since Sculta joined: one program that is also an MCP server and an agent skill, added by name, not by bumping the number.
        // 35 since five Rust programs joined, 44 since nine small offline programs that winget carries joined, 50 since six for media, documents and social sites did.
        Assert.Equal(50, IntegrationCatalog.All.Count);
        Assert.Equal(50, IntegrationCatalog.All.Select(entry => entry.Id).Distinct().Count());
        foreach (var id in new[] { "mistral-rs", "goose", "terminator" })
            Assert.Equal(IntegrationInstall.Guided, IntegrationCatalog.Get(id)!.Install);
        // One step, at one exact version.
        foreach (var id in new[] { "rtk", "llmfit", "ast-grep", "fd", "jq", "duckdb", "typst", "pandoc", "uv", "ruff", "gitleaks" })
            Assert.NotEmpty(IntegrationCatalog.Get(id)!.WingetVersion);
        foreach (var id in new[] { "freellmapi", "lemo-opuscar", "ponytail", "agent-reach", "openmontage", "open-higgsfield", "voicestudio", "openseo", "appflowy",
            "openwhispr", "openproject", "cal-diy", "chatwoot", "cap", "floorplan" })
            Assert.NotNull(IntegrationCatalog.Get(id));
        foreach (var id in new[] { "moviepy", "editly", "remotion", "piper-tts", "espeak-ng", "comfyui", "imagemagick", "blender-mcp", "sculta" })
            Assert.NotNull(IntegrationCatalog.Get(id));
        // The one entry that exists because another catalogue row needs the program on the PATH: mcp-ripgrep runs rg, and the library is
        // the only place T-Rex installs a program from a pinned package. comfyui-mcp-server, cc-blender-skill and remotion-skills are here
        // for the same reason, supporting ComfyUI, Blender and Remotion.
        Assert.NotNull(IntegrationCatalog.Get("ripgrep"));
        foreach (var entry in IntegrationCatalog.All)
        {
            Assert.Matches(@"^[\w.-]+/[\w.-]+$", entry.Repository);
            Assert.NotEmpty(entry.License);
            Assert.NotEmpty(entry.Concerns);
            Assert.StartsWith("https://", entry.InstallUrl);
            foreach (var team in entry.TeamReasons.Keys) Assert.True(JobTeamCatalog.Get(team) is not null, $"{entry.Id} names unknown team {team}");
            if (entry.Install == IntegrationInstall.Command) { Assert.True(entry.Managed || entry.InstallFile.Length > 0 && entry.InstallArguments.Count > 0, entry.Id); }
        }
        // Not every project suits every team.
        Assert.All(JobTeamCatalog.All, team => Assert.True(IntegrationCatalog.All.Count(entry => entry.TeamReasons.ContainsKey(team.Id)) < 12));
    }

    [Fact]
    public void Recommendations_explain_why_and_respect_declined_and_installed()
    {
        using var sandbox = new Sandbox("library");
        var settings = new TrexSettings();
        var manager = new IntegrationManager(sandbox.Platform, new ProcessRunner(sandbox.Platform), () => settings, () => { });
        var video = manager.RecommendedFor("advertising-marketing");
        Assert.NotEmpty(video);
        Assert.All(video, view => Assert.False(string.IsNullOrWhiteSpace(view.RecommendedReason)));
        Assert.DoesNotContain(manager.RecommendedFor("software-builder"), view => view.Entry.Id == "openmontage");
        manager.Decline("openmontage");
        Assert.DoesNotContain(manager.RecommendedFor("advertising-marketing"), view => view.Entry.Id == "openmontage");
        manager.MarkInstalled("cap");
        Assert.DoesNotContain(manager.RecommendedFor("advertising-marketing"), view => view.Entry.Id == "cap");
        Assert.Equal(IntegrationStatus.Installed, manager.View(IntegrationCatalog.Get("cap")!).Status);
        manager.Forget("cap");
        Assert.Equal(IntegrationStatus.Available, manager.View(IntegrationCatalog.Get("cap")!).Status);
    }

    [Fact]
    public async Task Guided_projects_never_run_a_command_and_installs_do_not_duplicate()
    {
        using var sandbox = new Sandbox("library-install");
        var settings = new TrexSettings();
        var manager = new IntegrationManager(sandbox.Platform, new ProcessRunner(sandbox.Platform), () => settings, () => { });
        var guided = await manager.InstallAsync(IntegrationCatalog.Get("openmontage")!, null, CancellationToken.None);
        Assert.False(guided.Succeeded);
        Assert.Contains("official steps", guided.Message);
        Assert.Empty(settings.Integrations);
    }

    [Fact]
    public void Find_skills_is_pinned_to_the_upstream_commit_and_validates()
    {
        var skill = SkillManager.BuiltInCatalog().Skills.Single(item => item.Id == "find-skills");
        Assert.Equal("vercel-labs/skills", skill.Source!.Repository);
        Assert.Matches("^[0-9a-f]{40}$", skill.Source.Commit);
        Assert.Equal("skills/find-skills", skill.Source.BasePath);
        Assert.All(skill.Source.Files, file => Assert.Matches("^[0-9a-f]{64}$", file.Sha256));
        Assert.Empty(SkillManager.ValidateManifest(skill, fromCatalog: true));
        Assert.Contains("node", skill.RequiredTools);
    }

    [Fact]
    public void Weekly_token_budget_is_gone_from_settings()
    {
        Assert.Null(typeof(AgentOptions).GetProperty("WeeklyTokenBudget"));
        var read = System.Text.Json.JsonSerializer.Deserialize<AgentOptions>("""{"WeeklyTokenBudget": 5000, "Confidence": 70}""");
        Assert.Equal(70, read!.Confidence); // an old saved file still loads
    }

    [Fact]
    public async Task Antigravity_quota_is_read_from_a_live_hub_and_unavailable_without_one()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-agy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(await AntigravityQuota.ReadAsync(folder, CancellationToken.None));
            File.WriteAllText(Path.Combine(folder, "hub_1.json"), $$"""{"pid":{{Environment.ProcessId}},"httpPort":4242,"csrfToken":"fixture","lsVersion":"1"}""");
            var handler = new Fixture(request =>
            {
                Assert.Equal("fixture", request.Headers.GetValues("X-Codeium-Csrf-Token").Single());
                Assert.EndsWith("/GetUserStatus", request.RequestUri!.AbsolutePath);
                return """{"userStatus":{"planStatus":{"planInfo":{"planName":"Pro"}},"cascadeModelConfigData":{"clientModelConfigs":[{"label":"Gemini Pro","quotaInfo":{"remainingFraction":0.6,"resetTime":"2026-11-24T10:00:00Z"}}]}}}""";
            });
            var usage = await AntigravityQuota.ReadAsync(folder, CancellationToken.None, handler);
            Assert.NotNull(usage);
            Assert.Equal(40, usage!.Windows.Single().UsedPercent, 3);
            Assert.NotNull(usage.Windows.Single().ResetsAt);
        }
        finally { Directory.Delete(folder, true); }
    }

    private sealed class Fixture(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request), Encoding.UTF8, "application/json") });
    }
}
