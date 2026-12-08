using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 222: a green "Exit 0" badge, "Reported exit 0" in the feed and "Exit 1" in red put a developer's number
/// where a person expects a status. Zero is not news, and on failure the words say what happened.
/// </summary>
public sealed class ExitCodeIsNotAStatusTests
{
    [Fact]
    public void No_surface_shows_a_zero_exit_code()
    {
        foreach (var file in new[] { "Pages/HomeLiveView.cs", "Pages/RuntimeDetailsView.cs", "Pages/ActivityProjection.cs", "Pages/HomePage.cs", "Pages/SessionsPage.cs" })
            Assert.DoesNotContain("\"Exit 0\"", Read(file));
        Assert.DoesNotContain("Exit \" + exit", Read("Pages/RuntimeDetailsView.cs"));
    }

    [Fact]
    public void A_failure_says_the_command_failed_and_the_code_stays_in_the_detail()
    {
        Assert.Contains("\"The command failed\"", Read("Pages/HomeLiveView.cs"));
        Assert.Contains("\"The command failed\"", Read("Pages/ActivityProjection.cs"));
        // The detail panel is the one place a number is allowed, and it is named there.
        Assert.Contains("Kit.Badge(\"Failed · exit \" + exit", Read("Pages/RuntimeDetailsView.cs"));
    }

    private static string Read(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, "src", "Trex.Desktop", path));
    }
}
