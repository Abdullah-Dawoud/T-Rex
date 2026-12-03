using Trex.Core.Orchestration;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>M1: the recovery page offers only choices the engine honours.</summary>
public sealed class RecoverySettingsTests
{
    [Fact]
    public void Only_hand_off_within_the_team_and_stay_selected_are_offered()
    {
        Assert.Equal([RecoveryMode.AskBeforeSwitching, RecoveryMode.StaySelected], SettingsPage.RecoveryChoices.Select(choice => choice.Value));
        Assert.DoesNotContain(SettingsPage.RecoveryChoices, choice => choice.Label.Contains("Ask", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(SettingsPage.RecoveryChoices, choice => choice.Value == RecoveryMode.Preapproved);
    }
}
