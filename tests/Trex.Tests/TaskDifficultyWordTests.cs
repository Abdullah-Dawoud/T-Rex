using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 88: the difficulty fallback matches whole words, so "trace" is not "race" and "checklist" is not "list"; a planner's
/// stated difficulty always wins.
/// </summary>
public sealed class TaskDifficultyWordTests
{
    private static double Score(string objective) => RequestEngine.TaskDifficulty(new PlannedTask { Objective = objective }, "executor");

    [Fact]
    public void Trace_the_race_condition_counts_the_race_and_not_the_trace()
    {
        // "race" is a hard cue; "trace" must not count it a second time or on its own.
        Assert.True(Math.Abs(Score("Find the race condition") - Score("Trace the race condition")) < 0.01);
        Assert.True(Score("Trace the race condition") > Score("Trace the condition"));
    }

    [Theory]
    [InlineData("Trace the request path", "Path the request")]
    [InlineData("Update the checklist", "Update the thing")]
    [InlineData("Listen for events", "Wait for events")]
    [InlineData("Remove the commented code", "Remove the unused code")]
    public void Substrings_inside_other_words_do_not_count(string withSubstring, string plain) =>
        // Only the length term differs (a few characters); a keyword hit would move the score by 0.1.
        Assert.True(Math.Abs(Score(plain) - Score(withSubstring)) < 0.01, $"{Score(plain)} vs {Score(withSubstring)}");

    [Fact]
    public void Whole_words_and_stems_still_count()
    {
        Assert.True(Score("Fix the race in the scheduler") > Score("Fix the bug in the scheduler"));
        Assert.True(Score("Write the database migration") > Score("Write the database notes"));
        Assert.True(Score("Fix a typo in the readme") < Score("Fix a word in the guide"));
    }

    [Fact]
    public void A_stated_difficulty_wins_and_the_fallback_is_deterministic()
    {
        var task = new PlannedTask { Objective = "Trace the race condition", Difficulty = DifficultyTier.Filler };
        Assert.Equal(DifficultyTier.Filler, RequestEngine.TierOf(task, "executor"));
        var unstated = new PlannedTask { Objective = "Trace the race condition" };
        Assert.Equal(RequestEngine.TierOf(unstated, "executor"), RequestEngine.TierOf(unstated, "executor"));
    }
}
