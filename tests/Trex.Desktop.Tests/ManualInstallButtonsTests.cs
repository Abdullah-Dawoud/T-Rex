using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 181: "Copy command" copied "See the official instructions." when no command was recorded.</summary>
public sealed class ManualInstallButtonsTests
{
    [Fact]
    public void No_recorded_command_means_no_copy_button()
    {
        Assert.DoesNotContain("Copy command", AgentsPage.ManualInstallButtons(hasCommand: false));
        Assert.Equal("Copy command", AgentsPage.ManualInstallButtons(hasCommand: true)[1]);
    }
}
