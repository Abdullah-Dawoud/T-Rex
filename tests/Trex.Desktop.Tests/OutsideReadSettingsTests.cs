using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>P2: the outside-read settings are reachable in Permissions, default off, and say who enforces them.</summary>
public sealed class OutsideReadSettingsTests
{
    [Fact]
    public void Outside_reads_and_whole_computer_are_separate_switches_that_start_off()
    {
        var defaults = new PermissionSettings();
        var outside = Assert.Single(PermissionsView.Items, item => item.Label == "Read files outside the project");
        var whole = Assert.Single(PermissionsView.Items, item => item.Label == "Read the whole computer");
        Assert.False(outside.Get(defaults));
        Assert.False(whole.Get(defaults));
        Assert.Empty(defaults.OutsideFolders);
        outside.Set(defaults, true);
        Assert.True(defaults.ReadOutsideProject);
        Assert.False(defaults.ReadWholeComputer);
    }

    [Fact]
    public void The_folder_list_is_one_folder_per_line_and_the_page_says_T_Rex_enforces_it()
    {
        Assert.Equal(["C:\\Logs", "~/reports"], PermissionsView.OutsideFolderList("  C:\\Logs \r\n\r\n~/reports\nc:\\logs"));
        Assert.Contains("T-Rex enforces these lists", PermissionsView.OutsideReadNote);
        Assert.Contains("Codex", PermissionsView.OutsideReadNote);
    }
}
