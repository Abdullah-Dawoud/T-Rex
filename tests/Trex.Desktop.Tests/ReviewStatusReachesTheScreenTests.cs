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
        // falling back to one unnamed sentence. The words themselves are the copy lane's to set, so this asserts that
        // the outcomes a person can act on differently stay different sentences and that each carries its own caveat,
        // rather than repeating the text here where a rename arrives as a failure.
        var distinguishable = new[] { "Review Failed", "Review Skipped", "Review Off" };
        var labels = distinguishable
            .Select(reviewStatus => SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: reviewStatus))
            .ToArray();
        Assert.Equal(distinguishable.Length, labels.Distinct().Count());
        Assert.All(new[] { "Review Off", "Review Skipped", "Review Failed", "" }, reviewStatus => Assert.Contains(
            SessionStatusText.ReviewDetail(reviewStatus),
            SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: reviewStatus)));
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
