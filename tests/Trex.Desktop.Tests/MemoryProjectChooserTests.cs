using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 20: on a fresh install the top of the Memory page was an empty "Memory project" dropdown with no
/// explanation, which reads as a broken control.
/// </summary>
public sealed class MemoryProjectChooserTests
{
    [Fact]
    public void The_project_chooser_only_appears_when_there_is_a_choice()
    {
        Assert.False(MemoryPage.ShowProjectChooser(0));
        Assert.False(MemoryPage.ShowProjectChooser(1));
        Assert.True(MemoryPage.ShowProjectChooser(2));
    }

    [Fact]
    public void With_no_project_open_the_page_says_where_memory_goes()
    {
        Assert.Equal("Memory kept outside projects.\nOpen a project and this page shows that project's memory. What you kept here stays, and comes back when no project is open.", MemoryPage.ProjectNote(hasProject: false));
        Assert.Equal("", MemoryPage.ProjectNote(hasProject: true));
    }

    /// <summary>
    /// The tester's finding: the header said no project was open while the page showed trex-demo's memory, with nothing
    /// on the page naming it and no way to change it. The page now says whose memory it is showing, and the picker
    /// appears whenever the page shows a project the header does not.
    /// </summary>
    [Fact]
    public void The_page_names_the_project_whose_memory_it_shows_and_offers_the_way_to_change_it()
    {
        Assert.Equal("Showing memory kept outside projects.", MemoryPage.ScopeNote("", ""));
        Assert.Equal("Showing trex-demo's saved memory. No project is open in the header, so this page shows that project, not outside memory.",
            MemoryPage.ScopeNote("trex-demo", ""));
        Assert.Equal("Showing trex-demo's saved memory.", MemoryPage.ScopeNote("trex-demo", "trex-demo"));
        Assert.Equal("Showing trex-demo's saved memory. The project open in the header is shop-site; the picker above changes which one this page shows.",
            MemoryPage.ScopeNote("trex-demo", "shop-site"));
        // One project and the header showing none is exactly the case where the picker is the only way to change the page.
        Assert.True(MemoryPage.ShowProjectChooser(1, headerShowsAnother: true));
        Assert.False(MemoryPage.ShowProjectChooser(0, headerShowsAnother: true));
    }
}
