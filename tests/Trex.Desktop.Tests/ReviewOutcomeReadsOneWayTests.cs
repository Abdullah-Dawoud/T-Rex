using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 218: one review outcome was written four ways - "Output Ready — Review Incomplete", "Output ready · optional
/// review skipped", "Output ready · review failed" and "Review needed" - with mixed case and two separators. A person
/// could not tell whether two of them described the same situation.
/// </summary>
public sealed class ReviewOutcomeReadsOneWayTests
{
    [Theory]
    [InlineData("Review Skipped", "Completed · Review skipped")]
    [InlineData("Review Failed", "Completed · Review failed")]
    [InlineData("Review Off", "Completed · Review not recorded")]
    [InlineData("SelfChecked", "Completed · Checked by the agent itself")]
    [InlineData("", "Completed · Review incomplete")]
    public void A_delivered_result_says_Completed_and_the_review_outcome_beside_it(string reviewStatus, string expected) =>
        Assert.Equal(expected, SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: reviewStatus));

    [Fact]
    public void The_status_word_is_the_same_wherever_the_review_outcome_is_shown()
    {
        foreach (var status in new[] { "Review Skipped", "Review Failed", "Review Off", "SelfChecked", "" })
            Assert.StartsWith("Completed · ", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: status));
    }

    [Fact]
    public void The_activity_screen_says_the_same_thing()
    {
        // The screen shows the verdict the run recorded rather than writing its own version of it, and the word in front
        // of that verdict comes from the one table.
        Assert.Contains("ActivityOutcome.OutputReadyReviewIncomplete when item.Title.Length > 0 => item.Title", Read("Pages", "ActivityProjection.cs"));
        Assert.Contains("RunOutcomeWords.Completed", Read("Pages", "ActivityProjection.cs"));
        Assert.DoesNotContain("Output Ready — Review Incomplete", Read("Pages", "ActivityProjection.cs"));
    }

    [Fact]
    public void Review_needed_is_left_alone_because_that_run_did_not_deliver()
    {
        // "Review needed" is a different state: the run did not produce a result to call done. Making it say "Done"
        // would be the opposite mistake, so it keeps its own words.
        var partial = SessionStatusText.Label(SessionStatus.Partial);
        Assert.False(string.IsNullOrWhiteSpace(partial));
        foreach (var delivered in new[] { SessionStatus.Complete, SessionStatus.CompleteWithFallback, SessionStatus.OutputReadyReviewIncomplete })
            Assert.NotEqual(SessionStatusText.Label(delivered), partial);
        // The activity screen classifies the run the same way the status does, without this test owning either wording.
        Assert.Equal(ActivityOutcome.ReviewNeeded, ActivityProjection.Outcome(new RuntimeEvent { State = "Partial" }));
        Assert.NotEqual(
            ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Complete" }),
            ActivityProjection.OutcomeLabel(new RuntimeEvent { State = "Partial" }));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
