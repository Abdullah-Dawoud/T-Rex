using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 172: a non-https link made a wizard button do nothing, silently.</summary>
public sealed class WizardLinkTests
{
    [Theory]
    [InlineData("https://example.com/setup", true)]
    [InlineData("http://example.com/setup", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void Only_https_links_open(string url, bool opens) => Assert.Equal(opens, ConnectWizard.SafeLink(url) is not null);

    [Fact]
    public void The_refusal_says_why() => Assert.Contains("https", ConnectWizard.NotHttpsText);
}

/// <summary>Item 162: a failed step offers one primary action, the next thing to do, and the rest as secondary.</summary>
public sealed class ConnectWizardFailureActionTests
{
    [AvaloniaFact]
    public void A_failure_row_has_exactly_one_primary_action()
    {
        var retry = new Button(); retry.Classes.Add("subtle");
        var guide = new Button(); guide.Classes.Add("primary");
        var actions = ConnectWizard.FailureActions(retry, guide);
        Assert.Single(actions, action => action.Classes.Contains("primary"));
        Assert.True(actions[0].Classes.Contains("primary"), "The action the sentence names first is the primary one.");
        Assert.Contains("subtle", actions[1].Classes);
    }

    [AvaloniaFact]
    public void A_single_action_failure_is_still_a_primary()
    {
        var only = new Button(); only.Classes.Add("subtle");
        var actions = ConnectWizard.FailureActions(only);
        Assert.Single(actions);
        Assert.Contains("primary", actions[0].Classes);
    }
}
