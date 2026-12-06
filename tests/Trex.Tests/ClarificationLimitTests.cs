using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 53: the clarification guards (16 question batches, a repeated answered question) threw InvalidOperationException, which
/// the callers did not catch, so a normal guard ended the request as an internal error. The round now ends with the limit stated and the
/// answers already given kept.
/// </summary>
public sealed class ClarificationLimitTests
{
    private const string Ask = """{"goal_status":"NEEDS_INPUT","reason":"Need a choice.","question":"Which database should I use?","tasks":[]}""";

    private static async Task<Session> Run(Sandbox sandbox, IEngineHost host, Action<RequestEngine>? onEngine = null)
    {
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Set up the database", host, core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        onEngine?.Invoke(engine);
        return await engine.RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task More_than_sixteen_batches_end_the_round_with_the_stated_limit()
    {
        using var sandbox = new Sandbox("question-limit");
        sandbox.LeaderPlans(Ask);
        var host = new ScriptedHost(ApprovalDecision.Allow, "PostgreSQL");
        var session = await Run(sandbox, host, engine =>
        {
            for (var index = 0; index < 16; index++)
                engine.Session.QuestionHistory.Add(new PendingQuestion { Question = $"Earlier question {index}", Completed = true });
        });

        Assert.Empty(host.Questions);
        Assert.Contains("Clarification limit reached (16 question batches)", session.Outcome!.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", session.Outcome.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(session.Question);
        Assert.Equal(16, session.QuestionHistory.Count);
    }

    [Fact]
    public async Task A_repeated_answered_question_ends_the_round_with_the_answer_kept()
    {
        using var sandbox = new Sandbox("question-repeat");
        sandbox.LeaderPlans(Ask, Ask);
        var host = new ScriptedHost(ApprovalDecision.Allow, "PostgreSQL", "MySQL");
        var session = await Run(sandbox, host);

        Assert.Equal("Which database should I use?", Assert.Single(host.Questions));
        Assert.Contains("repeated an answered clarification", session.Outcome!.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", session.Outcome.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PostgreSQL", Assert.Single(session.Answers));
    }
}
