using System.Text.Json;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

public sealed class TrexInteractiveQuestionTests
{
    public const string Batch = """{"goal_status":"NEEDS_INPUT","questions":[{"id":"audience","prompt":"Choose audience","options":[{"id":"students","label":"Students"},{"id":"teachers","label":"Teachers"}]},{"id":"style","prompt":"Choose style","options":[{"id":"simple","label":"Simple"},{"id":"detailed","label":"Detailed"}]},{"id":"topic","prompt":"Choose topic","options":[{"id":"light","label":"Light"},{"id":"sound","label":"Sound"}]}],"tasks":[]}""";
    private const string Done = """{"goal_status":"COMPLETE","reason":"Answers retained","verification":"Structured responses read","tasks":[]}""";

    public static PendingQuestion Pending() => new() { From = "Connected agent", Questions = LeaderPlanParser.Parse(Batch, [], _ => null).Questions };

    [Fact]
    public void Three_steps_keep_two_choices_custom_answer_back_and_json_identity()
    {
        var batch = Pending();
        batch.Questions[0].Selected = ["students"];
        Assert.True(InteractiveQuestions.MoveNext(batch, out _));
        batch.Questions[1].Selected = ["simple"];
        Assert.True(InteractiveQuestions.MoveNext(batch, out _));
        InteractiveQuestions.MoveBack(batch);
        Assert.Equal(["simple"], batch.Questions[1].Selected);
        Assert.True(InteractiveQuestions.MoveNext(batch, out _));
        batch.Questions[2].Other = true; batch.Questions[2].CustomAnswer = "الضوء والعدسات";
        Assert.True(InteractiveQuestions.MoveNext(batch, out _));
        Assert.True(batch.Completed);
        using var response = JsonDocument.Parse(InteractiveQuestions.Responses(batch));
        Assert.Equal(batch.Id, response.RootElement.GetProperty("question_batch_id").GetString());
        var answers = response.RootElement.GetProperty("answers");
        Assert.Equal("students", answers[0].GetProperty("selected")[0].GetProperty("id").GetString());
        Assert.Equal("simple", answers[1].GetProperty("selected")[0].GetProperty("id").GetString());
        Assert.Equal("الضوء والعدسات", answers[2].GetProperty("custom_answer").GetString());
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude-code")]
    [InlineData("gemini-cli")]
    [InlineData("opencode")]
    public async Task Provider_independent_leader_protocol_continues_same_session_with_three_answers(string provider)
    {
        using var sandbox = new Sandbox("questions-" + provider);
        sandbox.LeaderPlans(Batch, Done);
        var core = sandbox.Core(); core.Settings.Leader = provider;
        core.Settings.Approvals.AskBeforeWrites = false;
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var host = new ChoiceHost();
        var engine = core.CreateRequest(sandbox.Project, "Create an educational explanation", host, core.BuildMembers(profile, agentIds: [provider]), profile, [], []);
        var id = engine.Session.Id;
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(id, session.Id);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal(1, host.Calls);
        Assert.Single(session.QuestionHistory);
        Assert.Null(session.Question);
        Assert.Contains("custom lesson topic", Assert.Single(session.Answers));
        Assert.Equal(0, host.Approvals);
    }

    [Fact]
    public async Task Recovered_unfinished_batch_keeps_identity_and_does_not_repeat_answered_steps()
    {
        using var sandbox = new Sandbox("question-recovery");
        sandbox.LeaderPlans(Done);
        var core = sandbox.Core(); core.Settings.Approvals.AskBeforeWrites = false;
        var batch = Pending(); batch.Questions[0].Selected = ["students"];
        Assert.True(InteractiveQuestions.MoveNext(batch, out _));
        var original = new Session { Project = sandbox.Project, Request = "Create an educational explanation", Question = batch, Status = SessionStatus.Cancelled };
        core.Sessions.Save(original);
        var restored = core.Sessions.Load(original.Id)!;
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var host = new ChoiceHost();
        var engine = core.CreateRequest(sandbox.Project, original.Request, host, core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], resumeSession: restored);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(original.Id, session.Id);
        Assert.Equal(1, host.InitialIndex);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal("students", session.QuestionHistory.Single().Questions[0].Selected.Single());
    }

    [Theory]
    [InlineData("codex", "codex")]
    [InlineData("claude-code", "claude")]
    [InlineData("gemini-cli", "gemini")]
    [InlineData("opencode", "opencode")]
    [InlineData("antigravity", "agy")]
    public async Task Shared_envelope_pauses_direct_adapter_then_resumes_once_with_structured_answers(string provider, string fake)
    {
        using var sandbox = new Sandbox("question-envelope-" + provider);
        sandbox.Mode(fake, "interactive-question");
        var core = sandbox.Core(); core.Settings.Leader = provider;
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var host = new ChoiceHost();
        var engine = core.CreateRequest(sandbox.Project, "Explain the lesson", host, core.BuildMembers(profile, agentIds: [provider]), profile, [], [], mode: ChatMode.Ask);
        var id = engine.Session.Id;
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal(id, session.Id);
        Assert.Equal(1, host.Calls);
        Assert.Equal(2, session.Runs.Count);
        Assert.Contains(session.Runs, run => run.Purpose.EndsWith("after clarification", StringComparison.Ordinal));
        if (provider == "antigravity")
        {
            Assert.DoesNotContain("--conversation", session.Runs[0].CommandLine);
            Assert.Contains("--conversation dd96958f-22bf-4f56-8c92-cd86a0cccb71", session.Runs[1].CommandLine);
        }
        Assert.Single(session.QuestionHistory);
        Assert.Contains("custom lesson topic", session.Answers.Single());
        Assert.Equal(0, host.Approvals);
    }

    [Fact]
    public async Task Declined_question_survives_terminal_state_and_round_trip()
    {
        using var sandbox = new Sandbox("question-decline");
        sandbox.LeaderPlans(Batch);
        var core = sandbox.Core(); core.Settings.Approvals.AskBeforeWrites = false;
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create a lesson", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.NotNull(session.Question);
        var restored = core.Sessions.Load(session.Id)!;
        Assert.Equal(session.Question.Id, restored.Question!.Id);
        Assert.False(restored.Question.Completed);
        Assert.Empty(restored.Answers);
    }

    [Fact]
    public async Task Cancelled_read_only_task_resumes_with_answers_before_review_and_stays_read_only()
    {
        using var sandbox = new Sandbox("question-task-recovery");
        sandbox.LeaderPlans(Done);
        var core = sandbox.Core(); core.Settings.Approvals.AskBeforeWrites = false;
        var batch = Pending(); batch.TaskId = "task-0001"; batch.AgentId = "codex";
        var original = new Session { Project = sandbox.Project, Request = "Inspect the project", Question = batch, Status = SessionStatus.Cancelled,
            Tasks = [new() { Id = "task-0001", Agent = "codex", Title = "Inspect project", Objective = "Inspect existing project; report findings without changes.", State = TaskState.Cancelled }] };
        core.Sessions.Save(original);
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, original.Request, new ChoiceHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], resumeSession: core.Sessions.Load(original.Id));
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(original.Id, session.Id);
        Assert.Equal(SessionStatus.Complete, session.Status);
        Assert.Equal(TaskState.Done, Assert.Single(session.Tasks).State);
        Assert.Equal(1, session.Tasks[0].Attempts);
        var resumed = Assert.Single(sandbox.FakeLog().Where(line => line.Contains("|executor|", StringComparison.Ordinal)));
        Assert.Contains("read-only", resumed);
        Assert.DoesNotContain("workspace-write", resumed);
        Assert.Single(session.QuestionHistory);
    }

    [Fact]
    public async Task Cancelled_write_task_requires_inspection_and_is_never_automatically_replayed()
    {
        using var sandbox = new Sandbox("question-write-recovery");
        sandbox.LeaderPlans("""{"goal_status":"BLOCKED","reason":"Inspect existing changes before repair","tasks":[]}""");
        var core = sandbox.Core(); core.Settings.Approvals.AskBeforeWrites = false;
        var batch = Pending(); batch.TaskId = "task-0001"; batch.AgentId = "codex";
        var original = new Session { Project = sandbox.Project, Request = "Update report", Question = batch, Status = SessionStatus.Cancelled,
            Tasks = [new() { Id = "task-0001", Agent = "codex", Objective = "Update report", AffectedFiles = ["report.txt"], State = TaskState.Cancelled }] };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, original.Request, new ChoiceHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], resumeSession: original);
        var session = await engine.RunAsync(CancellationToken.None);
        Assert.Equal(TaskState.RepairRequired, session.Tasks[0].State);
        Assert.Equal(0, session.Tasks[0].Attempts);
        Assert.DoesNotContain(sandbox.FakeLog(), line => line.Contains("|executor|", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "report.txt")));
    }

    [Fact]
    public void Optional_multi_select_and_required_validation_reject_unknown_choices()
    {
        var question = new InteractiveQuestion { Prompt = "Choose", Options = [new() { Id = "a", Label = "A" }, new() { Id = "b", Label = "B" }] };
        Assert.NotEmpty(InteractiveQuestions.Validate(question));
        question.Selected = ["unknown"]; Assert.NotEmpty(InteractiveQuestions.Validate(question));
        question.Selected = ["a", "b"]; Assert.NotEmpty(InteractiveQuestions.Validate(question));
        question.MultiSelect = true; Assert.Empty(InteractiveQuestions.Validate(question));
        question.Skipped = true; Assert.NotEmpty(InteractiveQuestions.Validate(question));
        question.Optional = true; Assert.Empty(InteractiveQuestions.Validate(question));
    }

    [Fact]
    public void Protocol_rejects_unbounded_or_duplicate_ids_and_keeps_plain_question_fallback()
    {
        var plain = LeaderPlanParser.Parse("""{"goal_status":"NEEDS_INPUT","question":"What topic?"}""", [], _ => null);
        var pending = new PendingQuestion { Question = plain.Question };
        InteractiveQuestions.Normalize(pending);
        Assert.Empty(pending.Questions[0].Options);
        Assert.Throws<ArgumentException>(() => InteractiveQuestions.Normalize(new() { Questions = [new() { Id = "same", Prompt = "One" }, new() { Id = "same", Prompt = "Two" }] }));
        Assert.Throws<ArgumentException>(() => InteractiveQuestions.Normalize(new() { Questions = Enumerable.Range(0, 9).Select(index => new InteractiveQuestion { Prompt = index.ToString() }).ToList() }));
    }

    private sealed class ChoiceHost : IEngineHost
    {
        public int Calls, Approvals, InitialIndex;
        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) { Approvals++; return Task.FromResult(ApprovalDecision.Deny); }
        public Task<string?> AskUserAsync(PendingQuestion pending, CancellationToken cancellationToken)
        {
            Calls++; InitialIndex = pending.CurrentIndex;
            while (!pending.Completed)
            {
                var question = pending.Questions[pending.CurrentIndex];
                if (pending.CurrentIndex < 2) question.Selected = [question.Options[0].Id];
                else { question.Other = true; question.CustomAnswer = "custom lesson topic"; }
                Assert.True(InteractiveQuestions.MoveNext(pending, out _));
            }
            return Task.FromResult<string?>(InteractiveQuestions.Responses(pending));
        }
    }
}
