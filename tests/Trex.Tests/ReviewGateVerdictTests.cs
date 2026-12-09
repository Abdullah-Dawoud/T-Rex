using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 94: the review gate passed any reply that opened with the pass token and did not contain the fail token, so a
/// reviewer that opened with the token and then said it could not confirm anything passed the gate.
/// </summary>
public sealed class ReviewGateVerdictTests
{
    [Theory]
    [InlineData("DEPARTMENT_REVIEW_PASS")]
    [InlineData("DEPARTMENT_REVIEW_PASS\nAuthorization checks are in place and the migration has a rollback script.")]
    [InlineData("DEPARTMENT_REVIEW_PASS: every gate has test evidence.")]
    [InlineData("""{"result":"DEPARTMENT_REVIEW_PASS\nScope and recovery checked."}""")]
    public void A_clean_pass_passes(string reply) => Assert.True(RequestEngine.ReviewPassed(reply));

    [Theory]
    [InlineData("DEPARTMENT_REVIEW_PASS\nHowever, I could not run the tests, so this is not verified.")]
    [InlineData("DEPARTMENT_REVIEW_PASS, but I cannot confirm the rollback works.")]
    [InlineData("DEPARTMENT_REVIEW_PASS\nThere is no evidence of authorization checks.")]
    [InlineData("DEPARTMENT_REVIEW_PASSED")]
    [InlineData("I think DEPARTMENT_REVIEW_PASS")]
    [InlineData("DEPARTMENT_REVIEW_PASS\nDEPARTMENT_REVIEW_FAIL: missing tests")]
    [InlineData("")]
    public void A_hedged_or_malformed_verdict_does_not_pass(string reply) => Assert.False(RequestEngine.ReviewPassed(reply));

    [Fact]
    public void A_failed_review_is_never_reported_as_complete_even_without_saved_outputs()
    {
        // The gate that was meant to check the work failed, so the request is not complete: the outputs are ready and the review failed.
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete,
            RequestEngine.DecideStatus(cancelled: false, "COMPLETE", leaderSucceeded: true, "Review Failed", recovered: false,
                productionEvidence: false, taskCount: 0, done: 0, unfinished: 0, providerStarted: true));
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete,
            RequestEngine.DecideStatus(cancelled: false, "COMPLETE", leaderSucceeded: true, "Review Failed", recovered: false,
                productionEvidence: true, taskCount: 1, done: 1, unfinished: 0, providerStarted: true));
    }

    [Fact]
    public void A_skipped_optional_review_still_needs_saved_outputs_to_hold_completion_back()
    {
        Assert.Equal(SessionStatus.Complete,
            RequestEngine.DecideStatus(cancelled: false, "COMPLETE", leaderSucceeded: true, "Review Skipped", recovered: false,
                productionEvidence: false, taskCount: 0, done: 0, unfinished: 0, providerStarted: true));
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete,
            RequestEngine.DecideStatus(cancelled: false, "COMPLETE", leaderSucceeded: true, "Review Skipped", recovered: false,
                productionEvidence: true, taskCount: 1, done: 1, unfinished: 0, providerStarted: true));
    }

    [Fact]
    public void A_finished_request_names_which_review_outcome_happened()
    {
        // One state, several different situations: the user reads which one it was, not a shared "incomplete" for all of them. The wording is one
        // status word with the review outcome beside it, because finding 218 removed four sentences that said the same concept four ways with two
        // separators; this test was still asserting that removed vocabulary. The same five cases are asserted on the desktop side by
        // ReviewOutcomeReadsOneWayTests, which is the wording the product now produces.
        // c7c60eccd (wording lane, "One table says how a run ended") made Completed the word for a run that got its output ready.
        // Deliberately changed: a delivered result whose review did not pass is named "Needs a review" on every surface, and the review
        // outcome itself is said once beside it by SessionStatusText.ReviewDetail.
        Assert.Equal("Needs a review", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Failed"));
        Assert.Equal("Needs a review", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Skipped"));
        Assert.Equal("Needs a review", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete));
        Assert.Equal("Needs a review", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "SelfChecked"));
        Assert.Equal("Needs a review", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Self-certified review"));
        // The review outcome is still said once, beside the name, so nothing is lost by having one name.
        Assert.Equal("Review skipped", SessionStatusText.ReviewDetail("Review Skipped"));
        Assert.Equal("Checked by the agent itself", SessionStatusText.ReviewDetail("SelfChecked"));
    }

    [Theory]
    [InlineData("An agent needs you to sign in again.", true)]
    [InlineData("Not logged in: the session expired.", true)]
    [InlineData("authentication required", true)]
    [InlineData("Auth failed", true)]
    [InlineData("Check authorization for the deployment.", false)]
    [InlineData("The author of the change is unknown.", false)]
    [InlineData("Authorised scope covers the project.", false)]
    public void Only_a_real_sign_in_failure_offers_signing_in_again(string failureText, bool expected) =>
        Assert.Equal(expected, RequestEngine.NeedsSignIn(failureText));

    [Fact]
    public void A_review_that_did_not_pass_is_never_a_clean_finish_and_never_exits_zero()
    {
        // The saved outputs stay usable, but the review that guards them did not pass. The finishing line is a warning and the exit code
        // has its own value, so a pipeline can tell a failed review from a clean run and from a crash.
        Assert.False(SessionStatusText.IsClean(SessionStatus.OutputReadyReviewIncomplete));
        Assert.Equal(TimelineKind.Warning, SessionStatusText.CompletionKind(SessionStatus.OutputReadyReviewIncomplete));
        Assert.Equal(4, SessionStatusText.ExitCode(SessionStatus.OutputReadyReviewIncomplete));

        Assert.True(SessionStatusText.IsClean(SessionStatus.Complete));
        Assert.Equal(TimelineKind.Done, SessionStatusText.CompletionKind(SessionStatus.Complete));
        Assert.Equal(0, SessionStatusText.ExitCode(SessionStatus.Complete));
        Assert.Equal(130, SessionStatusText.ExitCode(SessionStatus.Cancelled));
        Assert.Equal(3, SessionStatusText.ExitCode(SessionStatus.Unverified));
        Assert.Equal(1, SessionStatusText.ExitCode(SessionStatus.Failed));
    }

    [Fact]
    public void A_result_prints_the_steps_the_user_can_take_and_no_bare_dash()
    {
        var outcome = new Outcome
        {
            Headline = "",
            Reason = "It failed.",
            Recovery =
            {
                new RecoveryOption { Label = "Retry", Detail = "Run the same request again." },
                new RecoveryOption { Label = "Use another agent", Detail = "Run the same request with a different agent." },
            },
        };
        var lines = SessionStatusText.ResultLines(SessionStatus.Failed, outcome);

        Assert.StartsWith("RESULT: ", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain(" - ", lines[0], StringComparison.Ordinal);
        Assert.Equal(2, lines.Count(line => line.StartsWith("Next: ", StringComparison.Ordinal)));
        Assert.Contains("Next: Retry - Run the same request again.", lines);
    }

    [Fact]
    public void A_run_that_reported_authentication_required_offers_signing_in_even_without_the_word()
    {
        // The provider's state is set and the text never says "sign in": the sign-in step still belongs in the recovery options.
        Assert.True(RequestEngine.NeedsSignInOffer("Check authorization for the deployment.", authenticationRequired: true));

        // No state recorded, but the failure text is a real sign-in failure: the text stays a second signal.
        Assert.True(RequestEngine.NeedsSignInOffer("Not logged in: the session expired.", authenticationRequired: false));

        // Neither signal: an ordinary authorization failure is not a sign-in problem.
        Assert.False(RequestEngine.NeedsSignInOffer("Check authorization for the deployment.", authenticationRequired: false));
    }

    [Fact]
    public void Every_ending_that_owes_a_next_step_says_so_and_a_clean_finish_does_not()
    {
        // One rule, read by the engine that builds the options and by the desktop that shows the buttons, so the two cannot drift apart again.
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.Failed));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.StartFailed));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.Partial));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.Unverified));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.Cancelled));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.OutputReadyReviewIncomplete));
        Assert.True(SessionStatusText.NeedsNextStep(SessionStatus.Interrupted));

        Assert.False(SessionStatusText.NeedsNextStep(SessionStatus.Complete));
        Assert.False(SessionStatusText.NeedsNextStep(SessionStatus.CompleteWithFallback));
        Assert.False(SessionStatusText.NeedsNextStep(SessionStatus.Running));
        // ExecutionReview keeps its own two actions on the desktop until the engine has the same shape; it is not a retry.
        Assert.False(SessionStatusText.NeedsNextStep(SessionStatus.ExecutionReview));
    }
}
