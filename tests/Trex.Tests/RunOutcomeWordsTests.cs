using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// One table for how a run ended. Four screens had their own: a stopped run was "Cancelled" in two of them and "Stopped"
/// in the header, a sign-in was "Needs sign-in" in one and "Authentication required" in the next, and one mapping printed
/// the recorded code itself. Every reader now asks this table.
/// </summary>
public sealed class RunOutcomeWordsTests
{
    [Theory]
    [InlineData("Ok", "Finished")]
    [InlineData("Complete", "Finished")]
    [InlineData("CompleteWithFallback", "Finished")]
    [InlineData("OutputReadyReviewIncomplete", "Finished")]
    [InlineData("NoResult", "No result")]
    [InlineData("StartFailed", "Could not start")]
    [InlineData("TimedOut", "Timed out")]
    [InlineData("AuthRequired", "Needs sign-in")]
    [InlineData("Failed", "Failed")]
    [InlineData("Unavailable", "Unavailable")]
    [InlineData("Interrupted", "Interrupted")]
    [InlineData("Partial", "Partly finished")]
    public void Each_recorded_outcome_has_one_word(string code, string word) => Assert.Equal(word, RunOutcomeWords.For(code));

    [Fact]
    public void A_run_the_person_stopped_is_cancelled_in_every_screen()
    {
        // The header already said "Stopped"; the chip and the graph said "Cancelled" for the same state. The person's act
        // is the word.
        Assert.Equal("Cancelled", RunOutcomeWords.For("Cancelled"));
        Assert.Equal("Cancelled", RunOutcomeWords.ForStatus(SessionStatus.Cancelled));
    }

    [Fact]
    public void A_code_the_table_does_not_know_is_said_to_be_recorded_rather_than_shown()
    {
        // No arm prints the code: "StartFailed" reaching a person's screen was the defect this replaces.
        Assert.Equal("Recorded", RunOutcomeWords.For("SomeFutureOutcome"));
        Assert.DoesNotContain("Future", RunOutcomeWords.For("SomeFutureOutcome"));
    }

    [Fact]
    public void A_session_status_reads_in_the_same_words_as_the_run_that_produced_it()
    {
        Assert.Equal("Finished", RunOutcomeWords.ForStatus(SessionStatus.Complete));
        Assert.Equal("Could not start", RunOutcomeWords.ForStatus(SessionStatus.StartFailed));
        Assert.Equal("Failed", RunOutcomeWords.ForStatus(SessionStatus.Failed));
    }
}
