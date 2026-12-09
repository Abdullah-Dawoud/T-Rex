using System.Linq;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 229 and 234: the review outcome was built in the engine and never reached the screen, so every state fell
/// back to one unnamed sentence, including a review the person had turned off in Settings.
/// </summary>
public sealed class ReviewStatusReachesTheScreenTests
{
    [Fact]
    public void Each_review_outcome_has_its_own_words()
    {
        // What this guards is that the outcome reaches the words at all: the bug it was written for had every state
        // falling back to one unnamed sentence. The words themselves are the copy lane's to set, and it has since set one
        // name for this state on purpose ("One name for a delivered result", 939eadec3a): "Needs a review", with the review
        // outcome said once as the detail beside it. This test used to demand three distinct status words; it now follows
        // the wording lane instead of arguing with it, and guards the part that is still this lane's business: the outcome
        // reaches the detail, and the detail rides with the state word rather than replacing it.
        var distinguishable = new[] { "Review Failed", "Review Skipped", "Review Off" };
        var labels = distinguishable
            .Select(reviewStatus => SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: reviewStatus))
            .ToArray();
        Assert.Single(labels.Distinct());
        // The state word is one, and the outcome is the detail beside it: the three outcomes still say three different things, and each
        // says something, so nothing falls back to a blank line where a person needs to know which review they got.
        var details = distinguishable.Select(SessionStatusText.ReviewDetail).ToArray();
        Assert.Equal(distinguishable.Length, details.Distinct().Count());
        Assert.All(details, detail => Assert.NotEmpty(detail));
    }

    [Fact]
    public void The_desktop_call_sites_hand_over_the_review_outcome()
    {
        foreach (var file in new[] { "ConversationList.cs", "HomePage.Conversation.cs", "HomePage.Slash.cs", "SessionsPage.cs", "UsageContributionView.cs" })
            Assert.Contains("ReviewStatus", Read("Pages", file));
        Assert.Contains("session.Outcome?.ReviewStatus", Read("Workspace.Background.cs"));
        Assert.DoesNotContain("Label(session.Status, false)", Read("Workspace.Background.cs"));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
