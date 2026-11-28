using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Tests;

public sealed class OrchestrationControlsTests
{
    [Fact]
    public void Ledger_keeps_verified_execution_across_instances()
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-ledger-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.True(new ExecutionLedger(path).Record("codex", "OpenAI", "gpt", read: true, write: false));
            Assert.False(new ExecutionLedger(path).Record("codex", "OpenAI", "gpt", read: true, write: false));
            var reloaded = new ExecutionLedger(path);
            Assert.Equal((true, false), reloaded.Get("codex", "OpenAI", "gpt"));
            Assert.Equal((false, false), reloaded.Get("codex", "OpenAI", "other-model"));
            Assert.True(reloaded.Record("codex", "OpenAI", "gpt", read: false, write: true));
            Assert.Equal((true, true), new ExecutionLedger(path).Get("codex", "OpenAI", "gpt"));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("2.0.14 (Claude Code)", false)]
    [InlineData("2.1.0", true)]
    [InlineData("3.0.2", true)]
    [InlineData("", true)]
    public void Claude_auth_command_is_used_only_when_the_build_has_it(string version, bool expected) =>
        Assert.Equal(expected, ClaudeCodeAdapter.SupportsAuthCommand(version));

    [Fact]
    public void Hard_tasks_score_higher_than_routine_ones()
    {
        var hard = new PlannedTask { Objective = "Debug the race condition in the auth migration", AffectedFiles = ["a.cs", "b.cs"] };
        var routine = new PlannedTask { Objective = "Fix a typo in the readme" };
        Assert.True(RequestEngine.TaskDifficulty(hard, "executor") > RequestEngine.TaskDifficulty(routine, "executor"));
    }
}
