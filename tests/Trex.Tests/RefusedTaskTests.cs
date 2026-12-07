namespace Trex.Tests;

/// <summary>
/// Work order item 91: a task that names no files used to pass verification whatever the reply said, so an agent that answered
/// "I could not do this" was recorded Done. Such a reply now fails the task.
/// </summary>
public sealed class RefusedTaskTests
{
    [Theory]
    [InlineData("I could not do this task: the tool is missing.", true)]
    [InlineData("BLOCKED: no access to the database.", true)]
    [InlineData("I can't help with that.", true)]
    [InlineData("We were unable to complete the request because the file is locked.", true)]
    [InlineData("I could not find any problems; the code is correct.", false)]
    [InlineData("Checked the project; no changes needed.", false)]
    [InlineData("Reviewed the plan. The task is blocked by nothing.", false)]
    public void A_reply_that_says_the_work_was_not_done_is_a_refusal(string reply, bool refused) =>
        Assert.Equal(refused, Trex.Core.Orchestration.RequestEngine.IsRefusal(reply));

    [Fact]
    public async Task A_task_whose_reply_says_it_could_not_do_the_work_is_failed_not_done()
    {
        using var sandbox = new Sandbox("refused-task");
        sandbox.LeaderPlans(
            """{"goal_status":"CONTINUE","reason":"Review it.","tasks":[{"id":"a","title":"Review the notes","objective":"Read the notes and summarise them","executor":"Antigravity","dependencies":[],"affected_files":[]}]}""",
            """{"goal_status":"BLOCKED","reason":"The review was not done.","verification":"","tasks":[]}""");
        sandbox.Mode("agy", "refuse");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "antigravity"]);
        var engine = core.CreateRequest(sandbox.Project, "Summarise the notes", new ScriptedHost(), members, profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        var task = Assert.Single(session.Tasks);
        Assert.Equal(Trex.Core.Sessions.TaskState.Failed, task.State);
        Assert.Contains("did not do the task", task.Error, StringComparison.Ordinal);
        Assert.NotEqual(Trex.Core.Sessions.SessionStatus.Complete, session.Status);
    }
}
