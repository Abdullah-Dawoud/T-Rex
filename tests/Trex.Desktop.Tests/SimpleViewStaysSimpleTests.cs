using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 226 and 232: the detailed timeline was open on a first run while its toggle read "Simple progress", and a
/// person who chose the simple view still met the step name, the clock and the counter in the header above it.
/// </summary>
public sealed class SimpleViewStaysSimpleTests
{
    [Fact]
    public void The_toggle_names_the_view_that_is_on()
    {
        Assert.Equal("Detailed activity: off", HomeLiveView.DetailedLabel(false));
        Assert.Equal("Detailed activity: on", HomeLiveView.DetailedLabel(true));
    }

    [Fact]
    public void A_chat_opens_on_the_detailed_view_and_the_toggle_says_so()
    {
        // The tree lines, the shimmer and the running dinosaur are what the person asked to see, so the default is
        // theirs to keep; only the label and the simple mode change.
        var view = Read("Pages", "HomeLiveView.cs");
        Assert.Contains("_timeline.IsVisible = true;", view);
        Assert.Contains("_toggle.Content = DetailedLabel(true);", view);
        Assert.DoesNotContain("Kit.Button(\"Simple progress\"", view);
    }

    [Fact]
    public void The_header_hides_its_detail_in_the_simple_view()
    {
        var header = Read("Pages", "LiveActivityHeader.cs");
        Assert.Contains("_step.IsVisible = !_simple &&", header);
        Assert.Contains("_clock.IsVisible = !_simple &&", header);
        Assert.Contains("_counter.IsVisible = !_simple &&", header);
        Assert.Contains("_quiet.IsVisible = !_simple &&", header);
        Assert.Contains("SetSimple(!_homeWork.DetailsOpen)", Read("Pages", "HomePage.cs"));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
