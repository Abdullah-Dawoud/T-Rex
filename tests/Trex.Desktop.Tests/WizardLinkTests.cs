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
