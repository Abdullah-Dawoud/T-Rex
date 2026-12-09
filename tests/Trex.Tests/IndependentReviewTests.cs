using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// The independent review exists to be honest about two things: the reviewer must run on a provider that did none of the work, and
/// an answer that is not the three lists is not a review. These tests hold both, and hold the wording to saying what was found
/// rather than judging the work.
/// </summary>
public class IndependentReviewTests
{
    private static readonly IReadOnlySet<string> Nobody = new HashSet<string>();

    [Fact]
    public void A_pinned_reviewer_on_another_provider_is_chosen()
    {
        var chosen = IndependentReview.ChooseReviewer(
            [("lead", "anthropic", true), ("reviewer", "openai", true)], "reviewer", Nobody, new HashSet<string> { "anthropic" });

        Assert.Equal("reviewer", chosen);
    }

    [Fact]
    public void A_pinned_reviewer_on_the_same_provider_is_refused_and_another_provider_is_used()
    {
        var chosen = IndependentReview.ChooseReviewer(
            [("lead", "anthropic", true), ("reviewer", "anthropic", true), ("other", "google", true)],
            "reviewer", Nobody, new HashSet<string> { "anthropic" });

        Assert.Equal("other", chosen);
    }

    [Fact]
    public void When_every_member_runs_on_the_workers_provider_nobody_is_chosen()
    {
        var chosen = IndependentReview.ChooseReviewer(
            [("lead", "anthropic", true), ("reviewer", "anthropic", true)], "reviewer", Nobody, new HashSet<string> { "anthropic" });

        Assert.Null(chosen);
    }

    [Fact]
    public void A_member_that_did_the_work_is_not_chosen_even_on_another_provider()
    {
        var chosen = IndependentReview.ChooseReviewer(
            [("helper", "google", true), ("other", "openai", true)], null, new HashSet<string> { "helper" }, new HashSet<string> { "anthropic" });

        Assert.Equal("other", chosen);
    }

    [Fact]
    public void A_member_that_cannot_plan_is_not_used_as_the_reviewer()
    {
        var chosen = IndependentReview.ChooseReviewer(
            [("executor", "google", false)], null, Nobody, new HashSet<string> { "anthropic" });

        Assert.Null(chosen);
    }

    [Fact]
    public void The_three_lists_are_read_from_the_answer()
    {
        var review = IndependentReview.Parse("""{"unsupported_claims":["Says the file was saved; no task wrote it"],"outside_request":["Rewrote the README"],"unchecked":["Nothing ran the tests"]}""");

        Assert.NotNull(review);
        Assert.Equal(["Says the file was saved; no task wrote it"], review!.UnsupportedClaims);
        Assert.Equal(["Rewrote the README"], review.OutsideRequest);
        Assert.Equal(["Nothing ran the tests"], review.Unchecked);
        Assert.Equal(3, review.Items);
    }

    [Fact]
    public void Free_prose_is_not_a_review()
    {
        Assert.Null(IndependentReview.Parse("I looked at it and it seems fine to me."));
    }

    [Fact]
    public void An_answer_missing_one_of_the_lists_is_not_a_review()
    {
        Assert.Null(IndependentReview.Parse("""{"unsupported_claims":[],"outside_request":[]}"""));
    }

    [Fact]
    public void An_answer_with_lists_that_are_not_text_is_not_a_review()
    {
        Assert.Null(IndependentReview.Parse("""{"unsupported_claims":[{"claim":"x"}],"outside_request":[],"unchecked":[]}"""));
    }

    [Fact]
    public void Empty_lists_say_plainly_that_nothing_was_found()
    {
        var review = IndependentReview.Parse("""{"unsupported_claims":[],"outside_request":[],"unchecked":[]}""")!;
        review.Reviewer = "Reviewer";

        Assert.True(review.Empty);
        Assert.Equal("Independent review by Reviewer: nothing the evidence does not support, nothing outside the request, nothing left unchecked.", IndependentReview.Line(review));
        Assert.Equal(IndependentReview.RecordedStatus, IndependentReview.StatusFor(review));
    }

    [Fact]
    public void The_line_counts_what_was_found_one_by_one()
    {
        var review = IndependentReview.Parse("""{"unsupported_claims":["a"],"outside_request":[],"unchecked":["b","c"]}""")!;
        review.Reviewer = "Reviewer";

        Assert.Equal("Independent review by Reviewer: 1 unsupported claim, 0 changes outside the request, 2 things left unchecked.", IndependentReview.Line(review));
        Assert.Equal("Independent review: 3 items", IndependentReview.StatusFor(review));
    }

    [Fact]
    public void The_added_section_asks_for_the_three_lists_and_keeps_the_repair_planning()
    {
        var prompt = IndependentReview.Section();

        Assert.Contains("\"unsupported_claims\"", prompt);
        Assert.Contains("\"outside_request\"", prompt);
        Assert.Contains("\"unchecked\"", prompt);
        Assert.Contains("Do not redo it", prompt);
        // The repair planning the round already did must survive the addition.
        Assert.Contains("still return the tasks that repair it", prompt);
    }

    [Fact]
    public void A_review_that_did_not_run_says_the_result_is_unreviewed()
    {
        Assert.Contains("unreviewed", IndependentReview.Failed("the agent did not answer"));
        Assert.Contains("unreviewed", IndependentReview.NoReviewer);
        Assert.Contains("unreviewed", IndependentReview.Unreadable);
    }
}
