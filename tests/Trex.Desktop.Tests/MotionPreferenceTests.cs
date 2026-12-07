using Xunit;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Tests;

/// <summary>Motion follows each platform's reduced-motion setting; it is not tied to running on Windows.</summary>
public sealed class MotionPreferenceTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("0\n", true)]
    [InlineData("1\n", false)]
    [InlineData("garbled", true)]
    public void On_macOS_motion_runs_unless_Reduce_motion_is_on(string? defaultsOutput, bool expected) =>
        Assert.Equal(expected, MotionPreference.Decide(windows: false, null, mac: true, defaultsOutput, null));

    [Theory]
    [InlineData(null, true)]
    [InlineData("true\n", true)]
    [InlineData("false\n", false)]
    public void On_Linux_motion_runs_unless_animations_are_turned_off(string? gsettingsOutput, bool expected) =>
        Assert.Equal(expected, MotionPreference.Decide(windows: false, null, mac: false, null, gsettingsOutput));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public void On_Windows_the_client_area_animation_setting_decides_as_before(bool? setting, bool expected) =>
        Assert.Equal(expected, MotionPreference.Decide(windows: true, setting, mac: false, null, null));
}
