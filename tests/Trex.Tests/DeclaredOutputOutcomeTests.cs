namespace Trex.Tests;

/// <summary>
/// Work order item 92: the final outcome check only knew 3D-home requests, so a Build request for a document could end Complete with
/// nothing delivered. The expected output now comes from the plan's declared outputs.
/// </summary>
public sealed class DeclaredOutputOutcomeTests
{
    [Fact]
    public async Task A_build_request_that_declares_a_document_and_produces_nothing_is_not_complete()
    {
        using var sandbox = new Sandbox("declared-output-outcome");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Write it.","tasks":[{"id":"a","title":"Write the report","objective":"Create report.md","executor":"Antigravity","dependencies":[],"affected_files":["report.md"]}]}""",
            """{"goal_status":"COMPLETE","reason":"The report is written.","verification":"Done.","tasks":[]}""");
        sandbox.Mode("agy", "no-files");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Create report.md with a project summary", new ScriptedHost(), members, profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(sandbox.Project, "report.md")));
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }

    [Fact]
    public void A_finished_task_or_a_delivered_file_is_not_missing()
    {
        using var sandbox = new Sandbox("declared-output-present");
        File.WriteAllText(Path.Combine(sandbox.Project, "page.html"), "<p>hi</p>");
        var session = new Trex.Core.Sessions.Session { Project = sandbox.Project };
        session.Tasks.Add(new() { Id = "a", State = Trex.Core.Sessions.TaskState.Failed, AffectedFiles = ["page.html", "missing.md", "src/*.cs"] });
        session.Tasks.Add(new() { Id = "b", State = Trex.Core.Sessions.TaskState.Done, AffectedFiles = ["deleted.txt"] });

        Assert.Equal(["missing.md"], Trex.Core.Orchestration.RequestedOutcomeValidator.MissingDeclaredOutputs(session));
    }
}
