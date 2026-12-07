using Trex.Core.Orchestration;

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
}
