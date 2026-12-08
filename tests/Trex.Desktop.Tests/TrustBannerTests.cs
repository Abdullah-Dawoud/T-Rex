using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 6 and 212: the folder-trust banner was a three-sentence technical paragraph with the risky answer
/// as the blue primary button. It is now the question, with the detail behind an expander and equal buttons.
/// </summary>
public sealed class TrustBannerTests
{
    [Fact]
    public void The_banner_is_the_question_and_the_detail_is_kept_but_folded_away()
    {
        Assert.Equal("Let the AI change files and run commands in this folder without asking each time?", HomePage.TrustBannerText);
        // The detail did not disappear with the plain wording: it says what the grant does and where it stops.
        Assert.Contains("run any command or script", HomePage.TrustBannerDetail);
        Assert.Contains("own shell", HomePage.TrustBannerDetail);
        Assert.Contains("Asking each time keeps T-Rex's approvals", HomePage.TrustBannerDetail);
        // One name for the state everywhere: the term the person never chose is gone from the interface.
        Assert.DoesNotContain("Restricted mode", HomePage.TrustBannerDetail);
    }

    [Fact]
    public void The_two_answers_are_two_answers_to_one_question()
    {
        // Finding 6: the banner offered the grant or "Restricted mode", which names the absence of the grant. What the app does in that mode is
        // ask first, so both buttons now answer the same question: this folder, trusted; or this folder, with T-Rex asking each time.
        Assert.Contains("Trust", HomePage.TrustBannerTrustLabel);
        Assert.Contains("asks", HomePage.TrustBannerRestrictedLabel);
        Assert.DoesNotContain("Restricted", HomePage.TrustBannerRestrictedLabel);
        // The middle the app already has is named where the person can act on it.
        Assert.Contains("Permissions page", HomePage.TrustBannerRestrictedHint);
    }

    [Fact]
    public void Full_access_keeps_the_limit_on_what_it_can_stop()
    {
        Assert.Contains("still ask when they go through T-Rex's own tools", Trex.Core.Orchestration.FullAccessPolicy.Explanation);
    }
}
