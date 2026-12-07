using Xunit;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

// Work order item 146: the live-page choice read like a project-membership check but was File.Exists(path) by precedence.
public sealed class LivePageSourceTests
{
    [Fact]
    public void A_live_page_outside_the_project_is_clearly_allowed_and_a_missing_one_uses_the_saved_copy()
    {
        var folder = Directory.CreateTempSubdirectory("trex-live-page-").FullName;
        try
        {
            var outside = Path.Combine(folder, "page.html");
            File.WriteAllText(outside, "<p>live</p>");
            var copy = Path.Combine(folder, "saved-copy.html");

            Assert.Equal(outside, WorkspacePanel.LivePageSource(outside, copy));
            Assert.Equal(copy, WorkspacePanel.LivePageSource(Path.Combine(folder, "gone.html"), copy));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
