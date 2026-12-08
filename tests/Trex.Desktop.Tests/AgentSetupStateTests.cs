using Trex.Core.Agents;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Nothing configured yet is a setup state, not a failure. T-Rex Models with no provider added used to report itself as
/// Broken, which the CLI printed as BROKEN and the card as Not working.
/// </summary>
public sealed class AgentSetupStateTests
{
    [Fact]
    public void Models_with_no_provider_added_is_a_setup_state_not_a_failure()
    {
        var adapter = new ProviderAdapter(() => [], new ProviderService(null!));
        var detection = adapter.Detect(null!);
        Assert.Equal(AgentStatus.SetupNeeded, detection.Status);
        Assert.Equal("No model provider is added yet.", detection.Reason);
    }

    [Fact]
    public void Models_with_a_provider_added_is_available()
    {
        var adapter = new ProviderAdapter(() => [new ProviderProfile { Id = "omniroute", Name = "OmniRoute gateway", BaseUrl = "http://localhost:20128/v1" }],
            new ProviderService(null!));
        Assert.Equal(AgentStatus.Available, adapter.Detect(null!).Status);
    }

    [Fact]
    public void The_setup_state_has_its_own_word_and_does_not_read_as_broken()
    {
        Assert.Equal("Setup needed", AgentStatusText.Label(AgentStatus.SetupNeeded));
        Assert.Equal("SETUP_NEEDED", AgentStatusText.Code(AgentStatus.SetupNeeded));
        Assert.NotEqual(AgentStatusText.Label(AgentStatus.Broken), AgentStatusText.Label(AgentStatus.SetupNeeded));
    }

    [Fact]
    public void The_setup_state_offers_the_setup_path_rather_than_a_broken_install()
    {
        Assert.Equal(AgentReadiness.NotInstalled, AgentReadinessText.From(AgentStatus.SetupNeeded, null));
        Assert.Equal("Setup needed", AgentsPage.StatusWord(AgentReadiness.NotInstalled, false, AgentStatus.SetupNeeded));
    }
}
