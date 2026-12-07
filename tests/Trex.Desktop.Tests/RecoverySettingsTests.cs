using Trex.Core.Orchestration;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// M1: the recovery page offers only choices the engine honours. Work order item 97: the engine now honours all three modes, so the page
/// offers ask, hand off without asking and stay, each labelled as it behaves.
/// </summary>
public sealed class RecoverySettingsTests
{
    [Fact]
    public void Each_recovery_mode_is_offered_with_a_label_that_says_what_it_does()
    {
        Assert.Equal([RecoveryMode.AskBeforeSwitching, RecoveryMode.Preapproved, RecoveryMode.StaySelected], SettingsPage.RecoveryChoices.Select(choice => choice.Value));
        Assert.StartsWith("Ask", SettingsPage.RecoveryChoices.Single(choice => choice.Value == RecoveryMode.AskBeforeSwitching).Label, StringComparison.Ordinal);
        Assert.Contains("without asking", SettingsPage.RecoveryChoices.Single(choice => choice.Value == RecoveryMode.Preapproved).Label, StringComparison.Ordinal);
    }
}
