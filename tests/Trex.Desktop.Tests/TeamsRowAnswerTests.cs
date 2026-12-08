using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A checklist row offered "Not now" and "Not for me" side by side with nothing on screen saying how they differ, and one of them was permanent.
/// The two answers now say which is which.
/// </summary>
public sealed class TeamsRowAnswerTests
{
    [Fact]
    public void The_temporary_answer_says_it_is_temporary()
    {
        Assert.Contains("for now", TeamsPage.SkipLabel);
    }

    [Fact]
    public void The_permanent_answer_says_what_it_stops()
    {
        Assert.Contains("again", TeamsPage.NeverAskLabel);
    }

    [Fact]
    public void The_two_answers_do_not_read_as_synonyms()
    {
        Assert.NotEqual(TeamsPage.SkipLabel, TeamsPage.NeverAskLabel);
        Assert.DoesNotContain("not ", TeamsPage.SkipLabel.ToLowerInvariant());
        Assert.DoesNotContain("not ", TeamsPage.NeverAskLabel.ToLowerInvariant());
    }
}
