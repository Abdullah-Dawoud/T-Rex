namespace Trex.Tests;

/// <summary>
/// Work order item 95: every file named after "updated" or "removed" in a reply became a mandatory claim resolved against the project
/// root, so "updated README.md" for docs/README.md and "removed app.ts's unused import" failed a correct run.
/// </summary>
public sealed class ProseFileClaimTests
{
    [Fact]
    public async Task A_short_file_name_and_a_possessive_mention_do_not_fail_verification()
    {
        using var sandbox = new Sandbox("prose-file-claims");
        Directory.CreateDirectory(Path.Combine(sandbox.Project, "docs"));
        File.WriteAllText(Path.Combine(sandbox.Project, "docs", "README.md"), "# Notes\n");
        File.WriteAllText(Path.Combine(sandbox.Project, "app.ts"), "export const a = 1;\n");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Tidy.","tasks":[{"id":"a","title":"Tidy the notes","objective":"Tidy the notes","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"COMPLETE","reason":"Tidied.","verification":"Done.","tasks":[]}""");
        sandbox.Mode("agy", "prose-claims");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Tidy the notes", new ScriptedHost(), members, profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var task = Assert.Single(session.Tasks);
        Assert.Equal(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.DoesNotContain("does not exist", task.Verification, StringComparison.Ordinal);
        Assert.DoesNotContain("still exists", task.Verification, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_named_file_that_is_nowhere_in_the_project_still_fails()
    {
        using var sandbox = new Sandbox("prose-file-claims-missing");
        File.WriteAllText(Path.Combine(sandbox.Project, "app.ts"), "export const a = 1;\n");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Tidy.","tasks":[{"id":"a","title":"Tidy the notes","objective":"Tidy the notes","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"BLOCKED","reason":"Stop.","verification":"","tasks":[]}""");
        sandbox.Mode("agy", "prose-claims");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Tidy the notes", new ScriptedHost(), members, profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var task = Assert.Single(session.Tasks, item => item.Id.EndsWith("a", StringComparison.Ordinal) || item.Title == "Tidy the notes");
        Assert.NotEqual(Trex.Core.Sessions.TaskState.Done, task.State);
        Assert.Contains("README.md does not exist", task.Verification, StringComparison.Ordinal);
    }
}
