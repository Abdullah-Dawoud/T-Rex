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

    [Fact]
    public void The_full_access_confirmation_says_what_the_grant_does_and_what_the_confirmations_cover()
    {
        var text = Workspace.FullAccessConfirmation;
        Assert.Contains("run any command or script", text);
        Assert.Contains("network without asking", text);
        Assert.Contains("own tools", text);
        Assert.Contains("own shell", text);
    }

    [Fact]
    public void The_folder_trust_banner_asks_one_plain_question()
    {
        // Plain wording pass: the banner is the question, and the technical detail moved out of it.
        var text = HomePage.TrustBannerText;
        Assert.Equal("Let the AI change files and run commands in this folder without asking each time?", text);
        Assert.DoesNotContain("shell", text);
        Assert.DoesNotContain("credentials", text);
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void The_text_never_promises_that_commands_scripts_or_network_still_ask(string text)
    {
        Assert.DoesNotContain("still ask", text);
        Assert.DoesNotContain("Commands, scripts, network", text);
    }
}
