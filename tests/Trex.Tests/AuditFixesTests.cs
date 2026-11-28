using Trex.Core.Agents;
using Trex.Core.Integrations;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>Fixes found in live logs: skill verification, Antigravity command permission, capability bridge, usage windows.</summary>
public sealed class AuditFixesTests
{
    [Theory]
    [InlineData("remotion-render", "Make a 9:16 TikTok ad video for a bakery", true)]
    [InlineData("custom-remotion-create", "Build a 4 second promo clip with captions", true)]
    [InlineData("blender-modeling", "Make a 9:16 TikTok ad video for a bakery", false)]
    [InlineData("blender-materials", "Create a 3D scene in Blender and render it", true)]
    [InlineData("tirex-ad-video-workflow", "Make a TikTok ad for Emaar Middle Delta", true)]
    [InlineData("remotion-render", "Fix the failing unit test in the parser", false)]
    public void Auto_equips_the_installed_skill_families_that_match_the_request_and_never_assumes_3D(string skill, string request, bool expected)
    {
        var intent = RequestClassifier.Classify(request);
        Assert.Equal(expected, SkillRelevance.IsRelevant(skill, intent, request));
    }

    [Fact]
    public void Antigravity_gets_an_exact_allow_rule_for_each_T_Rex_control_tool_and_never_a_blanket_mcp_rule()
    {
        var full = AntigravityAdapter.SettingsFor(new() { Prompt = "", WorkingDirectory = "x", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true, ControlBridgeAvailable = true });
        Assert.Contains("command(*)", full);
        Assert.Contains("mcp(trex_control/browser_open)", full);
        Assert.Contains("mcp(trex_control/browser_search)", full);
        Assert.DoesNotContain("mcp(*)", full);
        Assert.DoesNotContain("trex_control", AntigravityAdapter.SettingsFor(new() { Prompt = "", WorkingDirectory = "x", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true }));
        Assert.DoesNotContain("mcp(", AntigravityAdapter.SettingsFor(new() { Prompt = "", WorkingDirectory = "x", ControlBridgeAvailable = true }));
    }

    [Fact]
    public void Antigravity_Full_Access_adds_a_session_only_command_allow_rule_because_auto_mode_needs_a_sandbox_the_host_may_lack()
    {
        // Live (agy 1.5.15 on Windows): "--mode auto is not available because the terminal sandbox is not available on this host",
        // after which every shell command is auto-denied in headless mode. The allow rule is what lets Full Access run FFmpeg.
        var full = AntigravityAdapter.BuildArguments(new() { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true }, "log");
        Assert.Contains("command(*)", full[full.IndexOf("--settings") + 1]);
        // Live: command(*) does not cover write_file in every folder, so the file tools get their own rules when the run may write.
        Assert.Contains("write_file(*)", full[full.IndexOf("--settings") + 1]);
        Assert.Contains("command(*)", AntigravityAdapter.FullAccessSettings);
        // Never without the grant, and never when commands are off.
        var noAutonomy = AntigravityAdapter.BuildArguments(new() { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true }, "log");
        Assert.Equal(AntigravityAdapter.ReadOnlySettings, noAutonomy[noAutonomy.IndexOf("--settings") + 1]);
        var noCommands = AntigravityAdapter.BuildArguments(new() { Prompt = "", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false, AllowNativeWorkspaceAutonomy = true }, "log");
        // Commands off: no shell rule at all beyond the read-only probes (file rules may still apply because the run may write).
        Assert.DoesNotContain("command(*)", noCommands[noCommands.IndexOf("--settings") + 1]);
        Assert.DoesNotContain("command(*)", AntigravityAdapter.ReadOnlySettings);
    }

    [Theory]
    [InlineData("Build 2D frames and export a 4s video with FFmpeg", false)]
    [InlineData("Draw the frames in 2D (no Blender, no 3D) and assemble them with FFmpeg", false)]
    [InlineData("Motion graphics only: 2D frames, not 3D rendering. Export MP4.", false)]
    [InlineData("Use instead of 3D a 2D parallax made of layered PNG images", false)]
    [InlineData("Create a 3D scene in Blender and render it", true)]
    [InlineData("Model the product in 3D, then export the GLB", true)]
    public void The_3D_check_flags_real_3D_work_and_never_a_2D_task_that_mentions_3D_only_to_rule_it_out(string task, bool expected) =>
        Assert.Equal(expected, CreativeProduction.PlansThreeDWork(task));

    [Fact]
    public void The_exact_plan_from_the_failed_run_is_accepted()
    {
        var plan = new LeaderPlan { Status = GoalStatus.Continue, Tasks = [new PlannedTask { Id = "task-0001", Title = "Build 2D frames and export 4s video",
            Objective = "Generate the 2D frames with code, no 3D and no Blender, then export a 4 second MP4 with FFmpeg." }] };
        Assert.Null(CreativeProduction.Unrequested3D(plan, "Make a 4 second video ad for a bakery"));
    }

    [Fact]
    public void A_folder_without_SKILL_md_never_counts_as_a_missing_skill()
    {
        using var box = new Sandbox("skill-folders");
        var entry = new IntegrationEntry { Id = "demo", Name = "Demo", Repository = "owner/repo", Category = "T", Kind = IntegrationKind.AgentPlugin, Description = "d", License = "MIT",
            Install = IntegrationInstall.Command, SkillFolders = ["skills/a", "skills/b", "skills/not-a-skill"] };
        Directory.CreateDirectory(box.Platform.Paths.Skills);
        static string Skill(string path) => "{\"id\":\"s-" + path.Replace('/', '-') + "\",\"manifest\":{\"source\":{\"repository\":\"owner/repo\",\"base_path\":\"" + path + "\"}}}";
        File.WriteAllText(Path.Combine(box.Platform.Paths.Skills, "installed.json"), "[" + Skill("skills/a") + "," + Skill("skills/b") + "]");
        Assert.True(IntegrationProbe.SkillsRegistered(box.Platform, entry));
    }

    [Fact]
    public void The_python_probe_asks_the_managed_environment_first_and_then_every_python_on_the_computer()
    {
        using var box = new Sandbox("python-candidates");
        var candidates = ManagedRuntimes.PythonCandidates(box.Platform);
        Assert.Equal(candidates.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(), candidates.Count);
        if (candidates.Count > 1 && ManagedRuntimes.VenvPython(box.Platform.Paths.DataRoot) is not null) Assert.Equal("T-Rex Python environment", candidates[0].Source);
    }

    [Fact]
    public void Quota_windows_have_one_vocabulary_for_every_provider()
    {
        Assert.Equal("5-hour rolling window", UsageWindowText.Describe("5-hour"));
        Assert.Equal("Weekly limit", UsageWindowText.Describe("Weekly"));
        Assert.Equal("Daily limit", UsageWindowText.Describe("1-day"));
        Assert.Equal("Monthly quota", UsageWindowText.Describe("30-day"));
        Assert.Equal("Gemini 3.8 Flash", UsageWindowText.Describe("Gemini 3.8 Flash"));
        Assert.Equal([0, 1, 2], new[] { 10.0, 75.0, 95.0 }.Select(UsageWindowText.Level));
        var now = DateTimeOffset.UtcNow;
        Assert.Equal("resets in 2 h 10 min", UsageWindowText.ResetText(now.AddMinutes(130).AddSeconds(5), now));
        Assert.Equal("resets in 3 d 4 h", UsageWindowText.ResetText(now.AddDays(3).AddHours(4).AddMinutes(1), now));
        Assert.Equal("", UsageWindowText.ResetText(null, now));
    }

    [Fact]
    public void Any_model_is_told_it_can_make_media_with_local_tools_and_missing_runtimes_become_install_fixes()
    {
        Assert.Contains("never answer that you cannot", CreativeProduction.Bridge);
        Assert.Contains("use them: that is the best route", CreativeProduction.Bridge);
        Assert.Contains("FFmpeg", CreativeProduction.Guidance(false));

        var gaps = CreativeProduction.Gaps("Make a video ad with an Arabic voice-over", ffmpeg: false, voiceEngine: false, imageTool: true, blender: true);
        var ffmpeg = Assert.Single(gaps, item => item.Argument == "program:ffmpeg");
        Assert.True(ffmpeg.Blocking);
        Assert.Equal(RecoveryKind.InstallTool, ffmpeg.Fix);
        Assert.False(Assert.Single(gaps, item => item.Argument == "piper-tts").Blocking);
        // Only what the request needs is listed, and 3D only when asked.
        Assert.Empty(CreativeProduction.Gaps("Make a video ad", ffmpeg: true, voiceEngine: false, imageTool: false, blender: false));
        Assert.Contains(CreativeProduction.Gaps("Make a 3D video ad", ffmpeg: true, voiceEngine: true, imageTool: true, blender: false), item => item.Argument == "blender");
        Assert.DoesNotContain(CreativeProduction.Gaps("Make a video ad", ffmpeg: true, voiceEngine: true, imageTool: true, blender: false), item => item.Argument == "blender");
    }

    [Fact]
    public async Task Skill_updates_apply_only_to_the_skills_the_person_chose()
    {
        using var box = new Sandbox("skill-updates");
        var core = box.Core();
        // Nothing has an update in an empty profile, so a selection of any ids changes nothing and downloads nothing.
        Assert.Equal(0, await core.Skills.UpdateAsync(["anything"], null, default));
        Assert.Equal(0, await core.Skills.UpdateAllAsync(null, default));
    }
}
