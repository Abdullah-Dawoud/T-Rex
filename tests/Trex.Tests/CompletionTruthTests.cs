namespace Trex.Tests;

/// <summary>
/// Independent verification of completion truth: a run that says it wrote a file is only finished when the file is really there,
/// and a declared or claimed file that is missing, or only partly written, must leave the task failed rather than done.
/// Deterministic local fixtures only: the fake agent writes exactly the files the plan declares, and a mode decides which of them
/// it actually writes. No provider, no network, no project outside the sandbox.
/// </summary>
public sealed class CompletionTruthTests
{
    private static async Task<Trex.Core.Sessions.Session> Run(Sandbox sandbox, string mode, string goal, string affected)
    {
        sandbox.LeaderPlans(
            $$"""{"goal_status":"CONTINUE","reason":"Write it.","tasks":[{"id":"a","title":"Write the notes","objective":"{{goal}}","executor":"Antigravity","dependencies":[],"affected_files":[{{affected}}]}]}""",
            """{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked by the fake leader.","tasks":[]}""");
        sandbox.Mode("agy", mode);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, goal, new ScriptedHost(), members, profile, [], []);
        return await engine.RunAsync(CancellationToken.None);
    }

    private static Trex.Core.Sessions.TaskItem Only(Trex.Core.Sessions.Session session) => Assert.Single(session.Tasks);

    [Fact]
    public async Task A_written_file_is_verified_and_the_task_is_done()
    {
        using var sandbox = new Sandbox("completion-truth-real");
        var session = await Run(sandbox, "ok", "Create notes.txt with one line.", "\"notes.txt\"");

        var task = Only(session);
        Assert.Equal(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.True(File.Exists(Path.Combine(sandbox.Project, "notes.txt")));
        Assert.Contains("Verified existence/deletion of 1 claimed file", task.Verification, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_declared_file_the_run_never_wrote_fails_the_task()
    {
        using var sandbox = new Sandbox("completion-truth-missing");
        var session = await Run(sandbox, "no-files", "Create notes.txt with one line.", "\"notes.txt\"");

        var task = Only(session);
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "notes.txt")));
        Assert.NotEqual(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.Contains("notes.txt does not exist", task.Verification, StringComparison.Ordinal);
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task One_of_two_declared_files_written_fails_the_task_and_names_the_missing_one()
    {
        using var sandbox = new Sandbox("completion-truth-partial");
        var session = await Run(sandbox, "partial-files", "Create one.txt and two.txt.", "\"one.txt\",\"two.txt\"");

        var task = Only(session);
        Assert.True(File.Exists(Path.Combine(sandbox.Project, "one.txt")));
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "two.txt")));
        Assert.NotEqual(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.Contains("two.txt does not exist", task.Verification, StringComparison.Ordinal);
        Assert.DoesNotContain("one.txt does not exist", task.Verification, StringComparison.Ordinal);
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task A_reply_that_claims_a_file_the_run_never_wrote_fails_the_task()
    {
        using var sandbox = new Sandbox("completion-truth-false-claim");
        // Nothing is declared, so the only evidence is the reply: "Created notes.txt." with no file on disk.
        var session = await Run(sandbox, "false-claim", "Create notes.txt with one line.", "");

        var task = Only(session);
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "notes.txt")));
        Assert.NotEqual(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.Contains("notes.txt does not exist", task.Verification, StringComparison.Ordinal);
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task A_written_file_inside_a_subfolder_of_a_project_path_with_spaces_is_verified()
    {
        using var sandbox = new Sandbox("completion-truth-nested");
        var session = await Run(sandbox, "ok", "Create docs/summary.md with one line.", "\"docs/summary.md\"");

        var task = Only(session);
        Assert.Equal(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.True(File.Exists(Path.Combine(sandbox.Project, "docs", "summary.md")));
        Assert.Contains("Verified existence/deletion of 1 claimed file", task.Verification, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ask_answer_that_claims_a_file_the_run_never_wrote_is_not_complete()
    {
        using var sandbox = new Sandbox("completion-truth-ask-claim");
        sandbox.Mode("codex", "false-claim");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var engine = core.CreateRequest(sandbox.Project, "Add a line to notes.txt.", new ScriptedHost(), members, profile, [], [],
            mode: Trex.Core.Orchestration.ChatMode.Ask);
        var session = await engine.RunAsync(CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(sandbox.Project, "notes.txt")));
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }
}
