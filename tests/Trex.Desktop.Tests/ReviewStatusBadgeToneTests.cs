using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 230: a green check sat beside a word that says the review is incomplete. The green check belongs to a
/// finished result whose review also finished.
/// </summary>
public sealed class ReviewStatusBadgeToneTests
{
    [Fact]
    public void An_output_ready_result_without_its_review_is_not_green()
    {
        var incomplete = HomePage.StatusLook(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Skipped");
        Assert.Equal(Tone.Warning, incomplete.Tone);
        Assert.Equal(Icons.Alert, incomplete.Icon);
        // The tone and the icon belong to the badge; the words belong to the status text, so the badge is asserted
        // against that one source rather than against a copy of its wording.
        Assert.Equal(SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Skipped"), incomplete.Text);

        var off = HomePage.StatusLook(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Off");
        Assert.Equal(Tone.Warning, off.Tone);

        var complete = HomePage.StatusLook(SessionStatus.Complete);
        Assert.Equal(Tone.Success, complete.Tone);
        Assert.Equal(Icons.Check, complete.Icon);
    }
}
