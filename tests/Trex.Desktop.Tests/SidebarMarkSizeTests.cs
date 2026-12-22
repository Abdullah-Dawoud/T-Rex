using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>At 26 px the mark was a grey smudge with a beak; from 30 the jaw and the eye separate. The switch at the top of the sidebar draws both marks at 30.</summary>
public sealed class SidebarMarkSizeTests
{
    [Fact]
    public void The_sidebar_switch_draws_both_marks_at_30_px()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var shell = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Trex.Desktop", "MainWindow.cs"));
        Assert.Contains("new BrandMark(vertical ? 28 : 30, spino)", shell);
        Assert.DoesNotContain("new BrandMark(26)", shell);
    }
}
