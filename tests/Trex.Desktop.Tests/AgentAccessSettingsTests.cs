using Trex.Core.Agents;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Agent access in Settings: three levels per agent, and a header indicator while any level is above Standard.</summary>
public sealed class AgentAccessSettingsTests
{
    [Fact]
    public void The_header_names_each_agent_whose_access_is_above_Standard_and_is_empty_otherwise()
    {
        var settings = new TrexSettings();
        Assert.Equal("", SettingsPage.AccessIndicator(settings));
        settings.AgentOptions["claude-code"].NativeAccess = NativeAccessLevel.Full;
        settings.AgentOptions["codex"].NativeAccess = NativeAccessLevel.Extended;
        Assert.Equal("Codex: Extended access, Claude Code: Full access", SettingsPage.AccessIndicator(settings));
        // An agent without access levels never shows, whatever is stored for it.
        settings.AgentOptions["ollama"].NativeAccess = NativeAccessLevel.Full;
        Assert.DoesNotContain("ollama", SettingsPage.AccessIndicator(settings), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_offers_the_three_levels_with_Standard_first()
    {
        Assert.Equal([NativeAccessLevel.Standard, NativeAccessLevel.Extended, NativeAccessLevel.Full], SettingsPage.AccessChoices.Select(choice => choice.Value));
    }
}
