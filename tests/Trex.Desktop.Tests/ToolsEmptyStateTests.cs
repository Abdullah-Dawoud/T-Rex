using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 14: on first run Tools opened on Installed, whose only content was a card titled "Nothing matches." The
/// title contradicted its own body and read like a failed search.
/// </summary>
public sealed class ToolsEmptyStateTests
{
    [Fact]
    public void An_empty_installed_tab_says_nothing_is_installed_not_that_a_search_failed()
    {
        Assert.Equal("Nothing installed yet", ConnectionsPage.EmptyTitle("Installed", filtered: false));
        Assert.Equal("Nothing matches.", ConnectionsPage.EmptyTitle("Installed", filtered: true));
        Assert.Equal("Nothing matches.", ConnectionsPage.EmptyTitle("Discover", filtered: false));
        Assert.Equal("Nothing matches.", ConnectionsPage.EmptyTitle("Skills", filtered: false));
    }

    [Fact]
    public void The_hub_opens_on_discover_until_something_is_installed()
    {
        Assert.Equal("Discover", ConnectionsPage.DefaultTab(anythingInstalled: false));
        Assert.Equal("Installed", ConnectionsPage.DefaultTab(anythingInstalled: true));
    }
}
