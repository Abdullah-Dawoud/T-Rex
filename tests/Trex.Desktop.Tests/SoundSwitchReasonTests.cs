using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>"Sound when approval is needed" showed On beside a greyed switch with no reason; it is on, and disabled because Completion sound is off.</summary>
public sealed class SoundSwitchReasonTests
{
    [Fact]
    public void A_greyed_sound_switch_has_a_stated_reason()
    {
        Assert.Contains("Completion sound is off", SettingsPage.SoundAvailability(true, true, false));
        Assert.Equal("", SettingsPage.SoundAvailability(true, true, true));
        Assert.Contains("no supported audio player", SettingsPage.SoundAvailability(false, true, false));
        Assert.Contains("Turn on notifications", SettingsPage.SoundAvailability(true, false, false));
    }
}
