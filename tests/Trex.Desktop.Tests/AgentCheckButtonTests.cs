using Trex.Core.Agents;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 182: "Check sign-in" and "Test connection" ran the same test side by side.</summary>
public sealed class AgentCheckButtonTests
{
    [Fact]
    public void A_card_offers_one_check()
    {
        Assert.True(AgentsPage.ShowsCheckSignIn(passiveAuthCheck: false, AuthState.SignedOut));
        Assert.False(AgentsPage.ShowsCheckSignIn(passiveAuthCheck: false, AuthState.SignedIn));
        Assert.False(AgentsPage.ShowsCheckSignIn(passiveAuthCheck: true, AuthState.SignedOut));
    }
}
