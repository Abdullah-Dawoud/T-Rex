using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 194: the production permissions dialog picked its rows by their display labels.</summary>
public sealed class PermissionRowsTests
{
    [Fact]
    public void Rows_are_found_by_the_setting_they_change()
    {
        var rows = PermissionsView.ItemsFor(p => p.ReadFiles, p => p.WriteProject, p => p.RunCommands).ToList();
        Assert.Equal(3, rows.Count);
        var settings = new PermissionSettings();
        rows[1].Set(settings, false);
        Assert.False(settings.WriteProject);
        rows[1].Set(settings, true);
        Assert.True(settings.WriteProject);
        rows[2].Set(settings, true);
        Assert.True(settings.RunCommands);
    }
}
