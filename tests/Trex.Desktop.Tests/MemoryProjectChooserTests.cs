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
}
