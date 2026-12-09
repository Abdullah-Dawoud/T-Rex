using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>At 26 px the mark was a grey smudge with a beak; at 32 the jaw and the eye separate (frames compared at 1x, light and dark). The sidebar draws the master at 32.</summary>
public sealed class SidebarMarkSizeTests
{
    [Fact]
    public void The_sidebar_brand_row_draws_the_mark_at_32_px()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var shell = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Trex.Desktop", "MainWindow.cs"));
        Assert.Contains("_brandRow = Kit.Row(10, new BrandMark(32), ", shell);
        Assert.DoesNotContain("new BrandMark(26)", shell);
    }
}
