using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Sessions;

namespace Trex.Tests;

public class FixesBatchTests
{
    // ---- Quick replies: a greeting uses the fast model of the same family.

    private static ModelInfo M(string id, string provider = "google") => new() { Id = id, Provider = provider };

    private static readonly ModelInfo[] AntigravityCatalog =
    [
        M("gemini-4-hydrogen-high"), M("gemini-4-hydrogen-medium"), M("gemini-4-hydrogen-low"),
        M("gemini-3.8-flash-high"), M("gemini-3.8-flash-medium"), M("gemini-3.8-flash-low"),
        M("claude-sonnet-4-6", "anthropic"), M("gpt-oss-120b-medium", "openai"),
    ];

    [Fact]
    public void A_slow_reasoning_model_gets_the_flash_low_model_of_its_own_family_for_a_greeting() =>
        Assert.Equal("gemini-3.8-flash-low", QuickReplyModel.Pick(AntigravityCatalog, "gemini-4-hydrogen-medium"));

    [Theory]
    [InlineData("gemini-3.8-flash-low")]
    [InlineData("")]
    [InlineData(null)]
    public void A_model_that_is_already_fast_or_the_agent_default_is_kept(string? chosen) =>
        Assert.Null(QuickReplyModel.Pick(AntigravityCatalog, chosen));

    [Fact]
    public void A_quick_reply_never_moves_the_message_to_another_vendor()
    {
        // The only fast model listed belongs to another family: nothing changes.
        ModelInfo[] catalog = [M("claude-sonnet-4-6", "anthropic"), M("gemini-3.8-flash-low")];
        Assert.Null(QuickReplyModel.Pick(catalog, "claude-sonnet-4-6"));
        Assert.Null(QuickReplyModel.Pick(AntigravityCatalog, "a-model-that-is-not-listed"));
    }

    // ---- Reasoning effort is available for every agent and model.

    [Theory]
    [InlineData("low")]
    [InlineData("medium")]
    [InlineData("high")]
    [InlineData("max")]
    public void Every_effort_level_is_accepted_for_a_model_with_no_native_setting_and_becomes_a_prompt_instruction(string level)
    {
        using var sandbox = new Sandbox("effort-" + level);
        var core = sandbox.Core();
        var options = new AgentOptions { Model = "fixture/main" };
        options.SetEffort("", "fixture/main", level);
        core.Settings.AgentOptions["opencode"] = options;
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["opencode"]));
        Assert.Equal("", member.ModelConfigurationProblem);
        Assert.Equal(level, member.PromptEffort ?? member.Effort);
        Assert.Contains("Reasoning depth", ReasoningDepth.Instruction(level));
    }

    [Fact]
    public void Auto_effort_adds_no_instruction()
    {
        using var sandbox = new Sandbox("effort-auto");
        var core = sandbox.Core();
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main" };
        var member = Assert.Single(core.BuildMembers(core.SettingsStore.LoadProject(sandbox.Project), agentIds: ["opencode"]));
        Assert.Null(member.PromptEffort);
        Assert.Equal("", ReasoningDepth.Instruction(""));
    }

    // ---- Chat rename and delete act on the whole conversation.

    [Fact]
    public void A_conversation_is_deleted_turn_by_turn_from_the_store_and_the_list_and_renamed_on_every_turn()
    {
        using var sandbox = new Sandbox("chat-delete");
        var core = sandbox.Core();
        var first = new Session { Id = "t1", Request = "first question", Title = "first question" };
        var second = new Session { Id = "t2", Request = "second", ContinuedFrom = "t1" };
        var third = new Session { Id = "t3", Request = "third", ContinuedFrom = "t2" };
        foreach (var turn in new[] { first, second, third }) Assert.True(core.Sessions.Save(turn));

        // Rename: every turn carries the new name, so the list row (first turn) and the search (latest turn) agree.
        foreach (var id in new[] { "t1", "t2", "t3" })
        {
            var turn = core.Sessions.Load(id)!;
            turn.Title = "Renamed chat";
            Assert.True(core.Sessions.Save(turn));
        }
        Assert.All(core.Sessions.List(), summary => Assert.Equal("Renamed chat", summary.Title));
        Assert.Equal("Renamed chat", core.Sessions.Load("t1")!.Title);

        // Delete: no turn survives in the index or on disk.
        foreach (var id in new[] { "t1", "t2", "t3" }) core.Sessions.Delete(id);
        Assert.Empty(core.Sessions.List());
        Assert.Null(core.Sessions.Load("t1"));
    }

    // ---- Execution summary

    [Fact]
    public void The_execution_summary_lists_only_agents_that_ran_with_tokens_time_and_files()
    {
        var session = new Session { Id = "s", Request = "hello", Status = SessionStatus.Complete };
        session.Runs.Add(new RunRecord { Agent = "OpenCode", AgentId = "opencode", Provider = "opencode", Seconds = 40, Outcome = "Ok", Usage = new UsageReport { InputTokens = 100, OutputTokens = 20 } });
        session.Runs.Add(new RunRecord { Agent = "OpenCode", AgentId = "opencode", Seconds = 30, Outcome = "Ok", Usage = new UsageReport { InputTokens = 50, OutputTokens = 10 } });
        session.Runs.Add(new RunRecord { Agent = "Codex", AgentId = "codex", Seconds = 5, Outcome = "Ok" });
        session.Changes.Add(new FileChange { Path = "a.txt", Kind = "added" });
        session.Changes.Add(new FileChange { Path = "b.txt", Kind = "modified" });
        var summary = ExecutionSummary.Build(session);
        Assert.Equal(2, summary.Rows.Count);
        var opencode = summary.Rows.Single(row => row.Agent == "OpenCode");
        Assert.Equal(180, opencode.Tokens);
        Assert.Equal(70, opencode.Seconds);
        Assert.Equal(2, opencode.Runs);
        Assert.Null(summary.Rows.Single(row => row.Agent == "Codex").Tokens); // not reported is never invented
        Assert.Equal(180, summary.TotalTokens);
        Assert.Equal(75, summary.TotalSeconds);
        Assert.Equal(["a.txt", "b.txt"], summary.Files);
        Assert.False(summary.HasErrors);
    }

    [Fact]
    public void The_execution_summary_flags_errors()
    {
        var session = new Session { Id = "e", Request = "x", Status = SessionStatus.Failed };
        session.Runs.Add(new RunRecord { Agent = "Antigravity", AgentId = "antigravity", Seconds = 3, Outcome = "Failed" });
        Assert.True(ExecutionSummary.Build(session).HasErrors);
    }

    // ---- Antigravity (and every agent) is found at once on the next launch.

    [Fact]
    public void A_found_agent_path_and_a_verified_agent_are_remembered_for_the_next_launch()
    {
        using var sandbox = new Sandbox("agent-path");
        var first = sandbox.Core();
        var fake = Path.Combine(sandbox.Root, "agy.exe");
        File.WriteAllText(fake, "x");
        first.RememberAgentPath("antigravity", fake);
        first.MarkVerified("antigravity");

        var next = sandbox.Core(); // a fresh start of the app on the same settings folder
        Assert.Equal(fake, next.Registry.PersistedPath!("antigravity"));
        Assert.True(next.WasVerified("antigravity"));
        Assert.False(next.WasVerified("codex"));
    }
}
