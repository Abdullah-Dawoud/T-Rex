using Trex.Core.Agents;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A card states one fact once. An adapter that is not installed already says so on its status line and offers Install,
/// so the reason sentence underneath it is dropped there; states that name an action keep it.
/// </summary>
public sealed class AgentReasonLineTests
{
    [Theory]
    [InlineData(AgentStatus.NotInstalled, false, false)]
    [InlineData(AgentStatus.DetectedUnsupported, false, false)]
    [InlineData(AgentStatus.PlatformUnsupported, false, false)]
    [InlineData(AgentStatus.AuthRequired, true, true)]
    [InlineData(AgentStatus.Broken, true, true)]
    [InlineData(AgentStatus.Unknown, true, true)]
    [InlineData(AgentStatus.Supported, true, false)]
    [InlineData(AgentStatus.Available, true, false)]
    public void The_reason_sentence_shows_only_where_it_names_an_action(AgentStatus status, bool installed, bool expected) =>
        Assert.Equal(expected, AgentsPage.ShowsReasonLine(installed, status));
}
