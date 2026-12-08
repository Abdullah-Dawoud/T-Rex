using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 15: the hub opened with four count badges, six tabs, a search box and three dropdown filters
/// ("All types", "All sources", "Any team") above the first card. The three dropdowns now sit behind "Filters".
/// </summary>
public sealed class ToolsFiltersButtonTests
{
    [Fact]
    public void The_button_says_how_many_filters_are_narrowing_the_list()
    {
        Assert.Equal(0, ConnectionsPage.ActiveFilters("All types", "All sources", "Any team"));
        Assert.Equal("Filters", ConnectionsPage.FiltersLabel(0));
        Assert.Equal(1, ConnectionsPage.ActiveFilters("Skill", "All sources", "Any team"));
        Assert.Equal("Filters (1)", ConnectionsPage.FiltersLabel(1));
        Assert.Equal(3, ConnectionsPage.ActiveFilters("Skill", "Skills folder", "Research"));
        Assert.Equal("Filters (3)", ConnectionsPage.FiltersLabel(3));
    }

    [Fact]
    public void The_three_dropdowns_start_hidden_and_stay_visible_while_a_filter_is_on()
    {
        var page = File.ReadAllText(Source("ConnectionsPage.Hub.cs"));
        Assert.Contains("selectors.IsVisible = _filtersOpen || active > 0;", page);
        Assert.Contains("AutomationProperties.SetName(filters, \"Tools: Filters\");", page);
        Assert.Contains("\"Clear filters\"", page);
    }

    private static string Source(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "Trex.Desktop", "Pages", name);
    }
}
