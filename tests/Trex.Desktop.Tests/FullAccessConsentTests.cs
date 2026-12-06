using Trex.Desktop;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 14: the Full Access confirmation and the folder-trust banner say what the grant does (any command, scripts and network
/// without asking) and never promise that commands, scripts, network or sensitive actions still ask.
/// </summary>
public sealed class FullAccessConsentTests
{
    public static TheoryData<string> Texts => new() { Workspace.FullAccessConfirmation, HomePage.TrustBannerText };

    [Theory]
    [MemberData(nameof(Texts))]
    public void The_text_says_what_full_access_allows_and_what_the_confirmations_cover(string text)
    {
        Assert.Contains("run any command or script", text);
        Assert.Contains("network without asking", text);
        Assert.Contains("own tools", text);
        Assert.Contains("own shell", text);
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void The_text_never_promises_that_commands_scripts_or_network_still_ask(string text)
    {
        Assert.DoesNotContain("still ask", text);
        Assert.DoesNotContain("Commands, scripts, network", text);
    }
}
