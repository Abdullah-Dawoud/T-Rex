using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// One word for how a run ended, from a closed set: Completed, Failed, Stopped by you, Incomplete. Screens had their own
/// tables and disagreed: a stopped run was "Cancelled" in two of them and "Stopped" in the header, a sign-in was
/// "Needs sign-in" in one and "Authentication required" in the next, and one mapping printed the recorded code itself.
/// Every reader now asks this table.
/// </summary>
public sealed class RunOutcomeWordsTests
{
    private static readonly string[] ClosedSet = ["Completed", "Not finished", "Stopped by you", "Incomplete"];

    [Theory]
    [InlineData("Ok", "Completed")]
    [InlineData("Complete", "Completed")]
    [InlineData("CompleteWithFallback", "Completed")]
    [InlineData("OutputReadyReviewIncomplete", "Completed")]
    [InlineData("NoResult", "Incomplete")]
    [InlineData("Partial", "Incomplete")]
    [InlineData("Unverified", "Incomplete")]
    [InlineData("Interrupted", "Incomplete")]
    [InlineData("StartFailed", "Not finished · could not start")]
    [InlineData("TimedOut", "Not finished · timed out")]
    [InlineData("AuthRequired", "Not finished · needs sign-in")]
    [InlineData("Unavailable", "Not finished · unavailable")]
    [InlineData("Failed", "Not finished")]
    public void Each_recorded_outcome_has_one_word(string code, string word) => Assert.Equal(word, RunOutcomeWords.For(code));

    [Fact]
    public void A_run_the_person_stopped_is_stopped_by_you_in_every_screen()
    {
        // Only the person's own act may say this. A provider that ended without a result is Failed with a reason, and a run
        // that ended without them is Incomplete.
        Assert.Equal("Stopped by you", RunOutcomeWords.For("Cancelled"));
        Assert.Equal("Stopped by you", RunOutcomeWords.ForStatus(SessionStatus.Cancelled));
    }

    [Fact]
    public void Every_word_a_run_can_be_given_comes_from_the_closed_set()
    {
        // The set is the point: a screen may not invent a fifth word, and a word that is not one of the four cannot appear
        // as the first thing a person reads about a run.
        string[] codes = ["Ok", "Complete", "CompleteWithFallback", "OutputReadyReviewIncomplete", "NoResult", "Partial",
            "Unverified", "Interrupted", "StartFailed", "TimedOut", "AuthRequired", "Unavailable", "Failed", "Error",
            "Cancelled", "", "SomeFutureOutcome"];
        foreach (var code in codes)
        {
            var word = RunOutcomeWords.For(code);
            Assert.Contains(ClosedSet, lead => word == lead || word.StartsWith(lead + " · ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_code_the_table_does_not_know_is_called_incomplete_rather_than_shown()
    {
        // No arm prints the code: "StartFailed" reaching a person's screen was the defect this replaces. Nor may an unknown
        // ending claim the run completed or that the person stopped it.
        Assert.Equal("Incomplete", RunOutcomeWords.For("SomeFutureOutcome"));
        Assert.DoesNotContain("Future", RunOutcomeWords.For("SomeFutureOutcome"));
    }

    [Fact]
    public void A_session_status_reads_in_the_same_words_as_the_run_that_produced_it()
    {
        Assert.Equal("Completed", RunOutcomeWords.ForStatus(SessionStatus.Complete));
        Assert.Equal("Not finished · could not start", RunOutcomeWords.ForStatus(SessionStatus.StartFailed));
        Assert.Equal("Not finished", RunOutcomeWords.ForStatus(SessionStatus.Failed));
        Assert.Equal("Incomplete", RunOutcomeWords.ForStatus(SessionStatus.Interrupted));
    }
}
