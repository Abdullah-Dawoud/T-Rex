using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 55: CompleteAsync declared retainedVerifiedRaster and productionEvidence as constant false, so OutputReadyReviewIncomplete,
/// the "Output Ready" headline and Outcome.ProductionReady could never happen. They now come from the final deliverable check and the review.
/// </summary>
public sealed class ProductionReadyStatusTests
{
    private static SessionStatus Decide(string review, bool evidence, int done = 1, int unfinished = 0, string leader = "COMPLETE") =>
        RequestEngine.DecideStatus(false, leader, true, review, false, evidence, 1 + unfinished, done, unfinished, true);

    [Theory]
    [InlineData("Review Failed")]
    [InlineData("Review Skipped")]
    public void A_verified_deliverable_whose_review_did_not_pass_is_output_ready_review_incomplete(string review)
    {
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete, Decide(review, evidence: true));
    }

    [Fact]
    public void A_fully_reviewed_verified_deliverable_is_complete_and_production_ready()
    {
        var status = Decide("Agent review recorded", evidence: true);
        Assert.Equal(SessionStatus.Complete, status);
        Assert.True(SessionStatusText.IsSuccessful(status));
    }

    [Fact]
    public void Without_a_verified_deliverable_nothing_changes()
    {
        // Intentional behaviour change: a failed review is never complete, with or without saved output. The outputs may be ready, but the
        // gate that was meant to check them failed, so the request says both instead of reporting a clean completion.
        Assert.Equal(SessionStatus.OutputReadyReviewIncomplete, Decide("Review Failed", evidence: false));
        Assert.Equal(SessionStatus.Failed, Decide("", evidence: false, done: 0, unfinished: 1, leader: "BLOCKED"));
        Assert.Equal(SessionStatus.Partial, Decide("", evidence: true, done: 0, unfinished: 1, leader: "BLOCKED"));
    }

    [Fact]
    public void Only_a_file_that_passed_the_final_check_counts_as_evidence()
    {
        var session = new Session();
        session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Path = "draft.mp4", Intermediate = true, Verification = "Failed the final check: too short" });
        Assert.False(RequestEngine.HasVerifiedDeliverable(session));
        session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Path = "final.mp4", Verification = MediaQa.VerifiedPrefix + ": 35.1 s, video+audio" });
        Assert.True(RequestEngine.HasVerifiedDeliverable(session));
    }
}
