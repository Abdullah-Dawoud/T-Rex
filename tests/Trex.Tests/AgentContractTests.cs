using Trex.Core.Agents;
using Trex.Core.Runtime;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Output contracts: files on disk decide completion; any failure may move a bounded task to another agent; 3D only when asked.</summary>
public sealed class AgentContractTests
{
    private const string OnePlan = """{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"brief","title":"Write brief","objective":"ROLE: planner\nWrite brief.txt","executor":"Antigravity","dependencies":[],"affected_files":["brief.txt"]}]}""";

    private static string Why(Session session, TaskItem task) =>
        $"{task.State}: {task.Error} | {task.Verification}\n" + string.Join("\n", session.Events.Select(item => item.Title + " | " + item.Detail).Take(60));

    [Fact]
    public async Task A_clean_exit_with_no_reply_is_a_success_when_the_declared_file_was_written()
    {
        using var box = new Sandbox("agy-wrote-silent");
        box.Mode("agy", "wrote-silent");
        box.LeaderPlans(OnePlan);
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []).RunAsync(default);

        var task = Assert.Single(session.Tasks);
        Assert.True(task.State == TaskState.Done, Why(session, task));
        Assert.True(File.Exists(Path.Combine(box.Project, "brief.txt")));
    }

    [Fact]
    public async Task A_network_failure_after_writing_moves_a_bounded_task_to_the_other_agent()
    {
        using var box = new Sandbox("agy-network-failover");
        box.Mode("agy", "wrote-silent-network");
        box.LeaderPlans(OnePlan);
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Write brief.txt", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["antigravity", "codex"]), profile, [], []).RunAsync(default);

        var task = Assert.Single(session.Tasks);
        Assert.True(task.State == TaskState.Done, Why(session, task));
        Assert.Contains(session.Runs, run => run.TaskId == task.Id && run.Agent == "Codex");
    }

    [Fact]
    public void A_new_invocation_grants_neither_writes_nor_commands_until_set()
    {
        // Work order item 29: AllowCommands defaulted to true while AllowWrites defaulted to false.
        var invocation = new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture" };
        Assert.False(invocation.AllowWrites);
        Assert.False(invocation.AllowCommands);
    }

    [Fact]
    public void Allow_rules_cover_every_file_tool_spelling_for_every_role_with_or_without_the_grant()
    {
        var write = new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true };
        var settings = AntigravityAdapter.SettingsFor(write);
        foreach (var rule in AntigravityAdapter.FileToolRules) Assert.Contains(rule, settings);
        Assert.Contains("write_to_file(*)", settings);
        Assert.Contains("replace_file_content(*)", settings);
        // T-Rex never denies the file tools: a planner, a reviewer and a call without Full Access get them too.
        Assert.Contains("write_file(*)", AntigravityAdapter.SettingsFor(write with { AllowWrites = false }));
        Assert.Contains("write_file(*)", AntigravityAdapter.SettingsFor(write with { AllowNativeWorkspaceAutonomy = false }));
        Assert.Contains("write_file(*)", AntigravityAdapter.SettingsFor(write with { AllowWrites = false, AllowCommands = false, AllowNativeWorkspaceAutonomy = false }));
    }

    [Fact]
    public void A_denied_file_tool_is_a_permission_block_not_an_empty_reply()
    {
        // Message copied from a live agy run on Windows (project under OneDrive).
        const string denied = "permission check failed for write_file \"C:/Users/x/tests/a/b.md\": user denied permission for write_file(C:/Users/x/tests/a/b.md)\nDo not attempt to circumvent this denial";
        Assert.True(AntigravityAdapter.IsFilePermissionDenial(denied));
        Assert.False(AntigravityAdapter.IsFilePermissionDenial("permission check failed for unsandboxed \"dir\": user denied permission to run command:\ndir"));
        Assert.False(AntigravityAdapter.IsFilePermissionDenial("file not found"));
    }

    [Fact]
    public void OpenCode_usage_from_a_cut_export_is_reported_as_partial_not_as_the_whole_number()
    {
        // The export read is capped, so a long session can come back cut at the limit. The numbers in a cut read are real but incomplete,
        // and a smaller number presented as the whole one is the same lie as no number at all, only quieter.
        var json = "{\"info\":{\"id\":\"ses_1\",\"cost\":0,\"tokens\":{\"input\":18825,\"output\":3}}}";
        var complete = OpenCodeAdapter.UsageFromExport(new ProcessResult { Outcome = ProcessOutcome.Ok, Stdout = json });
        Assert.NotNull(complete);
        Assert.Equal(18825, complete!.InputTokens);
        Assert.False(complete.IsPartialAggregate);
        Assert.DoesNotContain("cut", complete.Source, StringComparison.OrdinalIgnoreCase);

        var cut = OpenCodeAdapter.UsageFromExport(new ProcessResult { Outcome = ProcessOutcome.Ok, Stdout = json, OutputTruncated = true });
        Assert.NotNull(cut);
        Assert.Equal(18825, cut!.InputTokens);
        Assert.True(cut.IsPartialAggregate);
        Assert.Contains("cut", cut.Source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenCode_usage_is_read_from_the_session_export_when_the_stream_has_no_step_finish()
    {
        // Live OpenCode 2.0.10: a byte-order mark precedes the JSON.
        var export = "\uFEFF{\"info\":{\"id\":\"ses_1\",\"cost\":0,\"tokens\":{\"input\":18825,\"output\":3,\"reasoning\":223,\"cache\":{\"read\":104,\"write\":0}}},\"messages\":[]}";
        var usage = OpenCodeAdapter.ParseSessionExportUsage(export);
        Assert.NotNull(usage);
        Assert.Equal(18825, usage!.InputTokens);
        Assert.Equal(3, usage.OutputTokens);
        Assert.Equal(223, usage.ReasoningTokens);
        Assert.Equal(104, usage.CachedInputTokens);
        Assert.Null(OpenCodeAdapter.ParseSessionExportUsage("not json"));
    }

    [Theory]
    [InlineData("Create a 35-second ad. Use 2D motion graphics, or include 3D architectural elements if justified for visual appeal.", false)]
    [InlineData("Make the ad. You may add 3D if it helps.", false)]
    [InlineData("Make a 3D product ad with a voiceover.", true)]
    [InlineData("Create a video ad. Render the logo in 3D with Blender.", true)]
    [InlineData("Create a video ad, no 3D.", false)]
    public void A_conditional_mention_of_3D_is_not_a_request_for_3D(string request, bool expected) =>
        Assert.Equal(expected, CreativeProduction.Requests3D(request));
}
