using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The counter beside the Skills search box. It says what it counts: the tab's own skills that survived the search and filters, out of that
/// tab's list. It used to read "73 of 75 skills", naming neither side, so on the Available tab the 75 read as available when it was the whole
/// catalog.
/// </summary>
public sealed class SkillsCounterTests
{
    [Fact]
    public void A_filtered_tab_says_what_the_two_numbers_are()
    {
        Assert.Equal("73 of 75 skills match the search and filters", SkillsPage.CountText(73, 75));
    }

    [Fact]
    public void An_unfiltered_tab_says_every_skill_is_shown()
    {
        Assert.Equal("All 75 skills", SkillsPage.CountText(75, 75));
    }

    [Fact]
    public void A_counter_that_hides_skills_says_which_ones_it_hid()
    {
        Assert.Equal("73 of 75 skills · 2 are for other systems", SkillsPage.CountText(73, 75, 2));
        Assert.Equal("73 of 75 skills · 1 is for other systems", SkillsPage.CountText(73, 75, 1));
    }

    [Fact]
    public void An_empty_result_still_names_both_sides()
    {
        Assert.Equal("0 of 75 skills match the search and filters", SkillsPage.CountText(0, 75));
    }
}
