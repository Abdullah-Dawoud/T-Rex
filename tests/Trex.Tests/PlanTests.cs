using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

public class PlanTests
{
    private static string? Resolve(string name) => name.ToLowerInvariant() switch { "codex" => "codex", "antigravity" => "antigravity", _ => null };

    private static LeaderPlan Parse(string json, List<TaskItem>? existing = null) => LeaderPlanParser.Parse(json, existing ?? [], Resolve);

    [Fact]
    public void Tasks_get_canonical_ids_and_dependencies_resolve_by_title()
    {
        var plan = Parse("""
            ```json
            {"goal_status":"CONTINUE","reason":"r","tasks":[
              {"id":"x","title":"Build API","objective":"o1","executor":"Codex","dependencies":[],"affected_files":["api.cs"]},
              {"id":"x2","title":"Test API","objective":"o2","executor":"antigravity","dependencies":["build api"],"affected_files":[]}]}
            ```
            """);
        Assert.Equal(["task-0001", "task-0002"], plan.Tasks.Select(task => task.Id));
        Assert.Equal(["task-0001"], plan.Tasks[1].Dependencies);
        Assert.Equal("antigravity", plan.Tasks[1].Agent);
    }

    [Theory]
    [InlineData("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"a","objective":"o","executor":"Codex","dependencies":["nope"]}]}""", "Unknown dependency")]
    [InlineData("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"a","objective":"o","executor":"Codex","dependencies":["a"]}]}""", "depends on itself")]
    [InlineData("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"a","objective":"o","executor":"Codex","dependencies":["b"]},{"id":"b","objective":"p","executor":"Codex","dependencies":["a"]}]}""", "cycle")]
    [InlineData("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"a","objective":"o","executor":"Robot"}]}""", "not an available agent")]
    [InlineData("""{"goal_status":"COMPLETE","reason":"r","tasks":[]}""", "requires verification")]
    [InlineData("""{"goal_status":"NEEDS_INPUT","reason":"r","tasks":[]}""", "requires a question")]
    [InlineData("""{"goal_status":"MAYBE","reason":"r"}""", "Invalid goal_status")]
    [InlineData("not json at all", "not valid JSON")]
    public void Invalid_plans_are_rejected_with_a_reason(string json, string expected)
    {
        var error = Assert.Throws<PlanException>(() => Parse(json));
        Assert.Contains(expected, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Failed_tasks_need_a_repair_task()
    {
        var existing = new List<TaskItem> { new() { Id = "task-0001", Title = "Write", State = TaskState.RepairRequired } };
        Assert.Throws<PlanException>(() => Parse("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"n","objective":"other","executor":"Codex"}]}""", existing));
        var plan = Parse("""{"goal_status":"CONTINUE","reason":"r","tasks":[{"id":"n","objective":"fix","executor":"Codex","repair_for":["Write"]}]}""", existing);
        Assert.Equal("task-0002", plan.Tasks[0].Id);
        Assert.Equal(["task-0001"], plan.Tasks[0].RepairFor);
    }

    /// <summary>The planner asked good questions in its own shape: no goal_status, eight choices, a repeated id. That is a question, not an error.</summary>
    [Fact]
    public void Questions_in_the_agents_own_shape_are_understood_the_first_time()
    {
        var choices = string.Join(",", Enumerable.Range(1, 8).Select(index => $$"""{"id":"c{{index}}","label":"Choice {{index}}"}"""));
        var plan = Parse($$"""{"trex_question":true,"questions":[{"id":"q","prompt":"Which services?","multi_select":true,"options":[{{choices}}]},{"id":"q","question":"Which style?","options":["Clean",{"id":"b","label":"Bold"},7]},"Anything else?"]}""");
        Assert.Equal(GoalStatus.NeedsInput, plan.Status);
        Assert.Equal(3, plan.Questions.Count);
        Assert.Equal(8, plan.Questions[0].Options.Count);
        Assert.Equal(["Clean", "Bold"], plan.Questions[1].Options.Select(option => option.Label));
        Assert.Equal(3, plan.Questions.Select(question => question.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("""{"tasks":[{"id":"a","title":"Write it","executor":"Codex"}]}""")]
    [InlineData("""{"goal_status":"in progress","tasks":[{"id":"a","objective":"Write it","executor":"Codex"}]}""")]
    public void Tasks_without_the_status_word_are_work_to_do(string json)
    {
        var plan = Parse(json);
        Assert.Equal(GoalStatus.Continue, plan.Status);
        Assert.Equal("Write it", Assert.Single(plan.Tasks).Objective);
    }

    [Fact]
    public void After_the_correction_round_a_plan_is_used_as_far_as_it_can_be_read()
    {
        LeaderPlan Lenient(string json) => LeaderPlanParser.Parse(json, [], name => name == "auto" ? "" : Resolve(name), lenient: true);
        var unknown = Lenient("""{"goal_status":"CONTINUE","tasks":[{"id":"a","objective":"o","executor":"Robot","dependencies":["a"]},{"id":"b","objective":"p","executor":"Codex","dependencies":["nope"]}]}""");
        Assert.Equal("", unknown.Tasks[0].Agent);
        Assert.Empty(unknown.Tasks[0].Dependencies);
        Assert.Equal(["task-0001"], unknown.Tasks[1].Dependencies); // an unclear order waits, it never starts early
        var cycle = Lenient("""{"goal_status":"CONTINUE","tasks":[{"id":"a","objective":"o","executor":"Codex","dependencies":["b"]},{"id":"b","objective":"p","executor":"Codex","dependencies":["a"]}]}""");
        Assert.Empty(cycle.Tasks[0].Dependencies);
        Assert.Equal(["task-0001"], cycle.Tasks[1].Dependencies);
        Assert.Contains("did not say", Lenient("""{"goal_status":"COMPLETE","reason":"r"}""").Verification);
        Assert.Throws<PlanException>(() => Lenient("""{"weather":"sunny"}"""));
    }

    [Fact]
    public void Executor_reply_contract_is_parsed()
    {
        const string reply = """Done. {"result":"Created a.txt","messages":[{"to":"Codex","type":"QUESTION","content":"Which DB?"},{"to":"Codex","type":"BOGUS","content":"x"}]}""";
        Assert.Equal("Created a.txt", ExecutorReply.ResultText("""{"result":"Created a.txt"}"""));
        var message = Assert.Single(ExecutorReply.Messages(reply));
        Assert.Equal(("Codex", "QUESTION", "Which DB?"), (message.To, message.Type, message.Content));
        Assert.Equal("plain text", ExecutorReply.ResultText("plain text"));
    }
}
