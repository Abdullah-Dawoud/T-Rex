using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// A run has nobody to ask. OpenCode's non-interactive runner answers every permission prompt itself with "reject"
/// (packages/opencode/src/cli/cmd/run.ts, the permission.asked handler), so a dispatch that is not told which folders are its own dies on
/// the first folder it touches outside the root OpenCode resolved. That is what stopped a read-only planning dispatch in a project the
/// person had opened and trusted: the first request in that project ran, the second identical one was refused before it started.
/// The rules name the folders the run works in and nothing else, so a person's own deny rules and OpenCode's .env prompt stay as they are.
/// </summary>
public sealed class OpenCodeProjectFolderTests
{
    private static AgentInvocation Call(string workingDirectory, string project = "", bool allowWrites = false, bool allowCommands = false) => new()
    {
        Prompt = "Check the file", WorkingDirectory = workingDirectory, ProjectFolder = project,
        AllowWrites = allowWrites, AllowCommands = allowCommands,
    };

    private static JsonElement Folders(AgentInvocation invocation)
    {
        using var document = JsonDocument.Parse(OpenCodeAdapter.PermissionEnvironment(invocation)!);
        return document.RootElement.GetProperty("external_directory").Clone();
    }

    private static string Pattern(string folder) => Path.Combine(Path.GetFullPath(folder), "*").Replace('\\', '/');

    [Fact]
    public void A_read_only_dispatch_is_still_told_which_folders_are_its_own()
    {
        // The dispatch that failed in the real session: no writes and no commands, so no --auto and no shell rule. It must carry the folder rule.
        var folders = Folders(Call(Path.GetTempPath()));
        Assert.Equal("allow", folders.GetProperty(Pattern(Path.GetTempPath())).GetString());
    }

    [Fact]
    public void A_run_started_in_a_scratch_folder_can_still_reach_the_project_it_was_asked_to_work_in()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "chat-scratch");
        var project = Path.Combine(Path.GetTempPath(), "a project with a space");
        var folders = Folders(Call(scratch, project));
        Assert.Equal("allow", folders.GetProperty(Pattern(project)).GetString());
        Assert.Equal("allow", folders.GetProperty(Pattern(scratch)).GetString());
    }

    [Fact]
    public void The_same_folder_twice_is_one_rule()
    {
        var folder = Path.GetTempPath();
        Assert.Single(Folders(Call(folder, folder)).EnumerateObject());
    }

    [Fact]
    public void Nothing_else_is_allowed_and_nothing_is_denied()
    {
        var folders = Folders(Call(Path.GetTempPath()));
        Assert.DoesNotContain(folders.EnumerateObject(), rule => rule.Name == "*");
        Assert.DoesNotContain(folders.EnumerateObject(), rule => rule.Value.GetString() != "allow");
    }

    [Fact]
    public void The_sentence_a_person_reads_has_no_folder_path_and_no_provider_word()
    {
        Assert.DoesNotContain("/", OpenCodeAdapter.PermissionRefusedReason);
        Assert.DoesNotContain("external_directory", OpenCodeAdapter.PermissionRefusedReason);
        Assert.DoesNotContain("auto-rejecting", OpenCodeAdapter.PermissionRefusedReason);
        Assert.Contains("cannot ask you", OpenCodeAdapter.PermissionRefusedReason);
    }

    [Fact]
    public void OpenCodes_own_refusal_line_is_recognised_and_ordinary_diagnostics_are_not()
    {
        Assert.True(OpenCodeAdapter.IsPermissionRefusal("! permission requested: external_directory (/home/x/*); auto-rejecting"));
        Assert.True(OpenCodeAdapter.IsPermissionRefusal("The user rejected permission to use this specific tool call."));
        Assert.False(OpenCodeAdapter.IsPermissionRefusal("error: model not found"));
        Assert.False(OpenCodeAdapter.IsPermissionRefusal(""));
        Assert.False(OpenCodeAdapter.IsPermissionRefusal(null));
    }

    [Fact]
    public void A_start_failure_the_person_reads_says_what_happened_and_what_to_do_and_no_paths()
    {
        var sentence = RequestEngine.StartFailureSentence(
            new AgentRunResult { Outcome = RunOutcome.NoResult, Reason = OpenCodeAdapter.PermissionRefusedReason }, changes: 0);
        Assert.Contains("could not start", sentence);
        Assert.Contains("No file in your project changed", sentence);
        Assert.Contains("Settings > Permissions", sentence);
        Assert.DoesNotContain("/home", sentence);
        Assert.DoesNotContain("external_directory", sentence);
        Assert.DoesNotContain("auto-rejecting", sentence);
        // When T-Rex did see changes, the sentence says how many instead of claiming nothing changed.
        Assert.Contains("1 changed file", RequestEngine.StartFailureSentence(
            new AgentRunResult { Outcome = RunOutcome.NoResult, Reason = OpenCodeAdapter.PermissionRefusedReason }, changes: 1));
    }

    [Fact]
    public async Task The_same_request_twice_in_one_trusted_project_runs_both_times()
    {
        using var box = new Sandbox("opencode-repeat");
        // The fake agent behaves like OpenCode's non-interactive runner: with no folder rule it refuses the permission itself.
        box.Mode("opencode", "permission-refused");
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath };
        // The dispatch that failed for real: read-only planning in the project the person opened and trusted.
        var planning = new AgentInvocation { Prompt = "You are the leader. Plan.", WorkingDirectory = box.Project, ProjectFolder = box.Project };
        var first = await adapter.RunAsync(detection, planning, default);
        var second = await adapter.RunAsync(detection, planning, default);
        Assert.True(first.Success, first.Reason);
        Assert.True(second.Success, second.Reason);
        Assert.Equal(2, box.FakeLog().Count(entry => entry.StartsWith("opencode-permission|", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_run_that_writes_files_in_a_trusted_project_ends_with_its_review_recorded()
    {
        using var box = new Sandbox("opencode-review-recorded");
        // Every dispatch behaves like OpenCode's non-interactive runner and refuses a folder no rule names, so this run only reaches the end
        // if the plan, the write and the read-only review after it are each told which folders are their own.
        box.Mode("opencode", "permission-refused");
        box.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Write the file.","tasks":[{"id":"a","title":"Write pass1.txt","objective":"Create pass1.txt with the single line: first run","executor":"OpenCode","dependencies":[],"affected_files":["pass1.txt"]}]}""",
            """{"goal_status":"COMPLETE","reason":"pass1.txt is written.","verification":"pass1.txt contains the single line: first run","tasks":[]}""");
        var core = box.Core();
        core.Settings.EnabledAgents = ["opencode"];
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Create a file named pass1.txt in this project with the single line: first run", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["opencode"]), profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", session.Timeline.Select(entry => entry.Text));
        Assert.True(File.Exists(Path.Combine(box.Project, "pass1.txt")), timeline);
        Assert.Equal("Agent review recorded", session.Outcome?.ReviewStatus);
        Assert.DoesNotContain("Review Failed", session.Outcome?.ReviewStatus ?? "", StringComparison.Ordinal);
        var dispatches = box.FakeLog().Where(entry => entry.StartsWith("opencode-permission|", StringComparison.Ordinal)).ToList();
        Assert.True(dispatches.Count >= 3, timeline);
        // The rule names the project exactly, spaces and non-ASCII included; the log holds the raw JSON, so it is read back as JSON.
        Assert.All(dispatches, entry =>
        {
            using var rules = JsonDocument.Parse(entry["opencode-permission|".Length..]);
            Assert.Equal("allow", rules.RootElement.GetProperty("external_directory").GetProperty(Pattern(box.Project)).GetString());
        });
    }

    [Fact]
    public async Task A_folder_this_request_was_never_given_still_gets_refused_and_says_so_in_words()
    {
        using var box = new Sandbox("opencode-untrusted-folder");
        box.Mode("opencode", "permission-refused");
        var elsewhere = Path.Combine(Path.GetTempPath(), "never-trusted-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("FAKE_OPENCODE_TOUCH", elsewhere);
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var detection = new AgentDetection { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath };
        // A dispatch that was asked about one folder and reaches for another: nothing names it, so OpenCode still refuses. The refusal is
        // correct and stays; what changes is that the person is told, in words, instead of being handed a permission path.
        var call = new AgentInvocation { Prompt = "Check the file", WorkingDirectory = box.Project, ProjectFolder = box.Project };

        var result = await adapter.RunAsync(detection, call, default);

        Assert.False(result.Success);
        Assert.Equal(AgentAvailabilityState.PermissionBlocked, result.Failure?.State);
        // The folder the run was started in is named, because a person cannot allow a folder nobody told them about. The folder the
        // dispatch reached for without being given it stays unnamed, which the two assertions below hold.
        Assert.Equal(OpenCodeAdapter.PermissionRefusedReasonFor(box.Project), result.Reason);
        Assert.DoesNotContain(elsewhere, result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("external_directory", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_review_that_could_not_run_is_described_in_the_same_plain_words()
    {
        var sentence = RequestEngine.ReviewFailureSentence(
            new AgentRunResult { Outcome = RunOutcome.NoResult, Reason = OpenCodeAdapter.PermissionRefusedReason }, changes: 2);
        Assert.Contains("review", sentence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2 changed files", sentence);
        Assert.Contains("Settings > Permissions", sentence);
        Assert.DoesNotContain("external_directory", sentence);
        Assert.DoesNotContain("auto-rejecting", sentence);
    }

    [Fact]
    public async Task A_chat_with_no_project_can_write_in_the_workspace_folder_it_was_given()
    {
        using var box = new Sandbox("opencode-chat-workspace");
        // The tester's chat had no project at all and was refused on T-Rex's own workspace folder for the conversation, so the refusal was
        // never only about project folders. A chat is still given a folder; the rules have to name that folder exactly as they name a project.
        box.Mode("opencode", "permission-refused");
        var core = box.Core();
        core.Settings.EnabledAgents = ["opencode"];
        var workspace = ConversationWorkspace.GetOrCreate(core.Platform.Paths.DataRoot);
        box.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Write the file.","tasks":[{"id":"a","title":"Write note.txt","objective":"Create note.txt with the single line: from the chat","executor":"OpenCode","dependencies":[],"affected_files":["note.txt"]}]}""",
            """{"goal_status":"COMPLETE","reason":"note.txt is written.","verification":"note.txt contains the single line: from the chat","tasks":[]}""");
        var profile = core.SettingsStore.LoadProject(workspace);
        var engine = core.CreateRequest(workspace, "Create a file named note.txt with the single line: from the chat", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["opencode"]), profile, [], [], projectless: true);

        var session = await engine.RunAsync(CancellationToken.None);

        var timeline = string.Join("\n", session.Timeline.Select(entry => entry.Text));
        Assert.True(File.Exists(Path.Combine(workspace, "note.txt")), timeline);
        var dispatches = box.FakeLog().Where(entry => entry.StartsWith("opencode-permission|", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(dispatches);
        Assert.All(dispatches, entry =>
        {
            using var rules = JsonDocument.Parse(entry["opencode-permission|".Length..]);
            Assert.Equal("allow", rules.RootElement.GetProperty("external_directory").GetProperty(Pattern(workspace)).GetString());
        });
    }
}
