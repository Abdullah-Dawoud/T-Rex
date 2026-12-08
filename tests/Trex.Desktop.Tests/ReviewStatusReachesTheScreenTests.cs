using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 229 and 234: the review outcome was built in the engine and never reached the screen, so every state fell
/// back to "Output Ready — Review Incomplete", including a review the person had turned off in Settings.
/// </summary>
public sealed class ReviewStatusReachesTheScreenTests
{
    [Fact]
    public void Each_review_outcome_has_its_own_words()
    {
        Assert.Equal("Output ready · review off in Settings", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Off"));
        Assert.Equal("Output ready · optional review skipped", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Skipped"));
        Assert.Equal("Output ready · review failed", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete, reviewStatus: "Review Failed"));
        Assert.Equal("Output Ready — Review Incomplete", SessionStatusText.Label(SessionStatus.OutputReadyReviewIncomplete));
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
