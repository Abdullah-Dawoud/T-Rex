using Trex.Core.Agents;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 12: each agent card carried up to six badges whose words overlapped, so "Ready", "Connected" and
/// "Installed" were used for each other across the app. One word now leads each card.
/// </summary>
public sealed class AgentStatusWordTests
{
    [Fact]
    public void The_four_states_have_one_word_each()
    {
        Assert.Equal("Ready", AgentsPage.StatusWord(AgentReadiness.InstalledReady, true, AgentStatus.Supported));
        Assert.Equal("Needs sign-in", AgentsPage.StatusWord(AgentReadiness.InstalledAuthRequired, true, AgentStatus.Supported));
        Assert.Equal("Not working", AgentsPage.StatusWord(AgentReadiness.InstalledBroken, true, AgentStatus.Supported));
        Assert.Equal("Not installed", AgentsPage.StatusWord(AgentReadiness.NotInstalled, false, AgentStatus.NotInstalled));
        Assert.Equal("Not for this system", AgentsPage.StatusWord(AgentReadiness.NotInstalled, false, AgentStatus.PlatformUnsupported));
        // Before the scan answers, the card knows nothing about an account, so it may not say "Needs sign-in": that word belongs to an
        // installed agent whose sign-in was checked and found missing. It is still checking, and says so.
        Assert.Equal("Checking", AgentsPage.StatusWord(AgentReadiness.Checking, false, AgentStatus.Supported));
        // After the scan has answered and the account was never asked about, "Checking" would be a lie in the other direction: nothing
        // is running, and the fact is that the sign-in was never checked.
        Assert.Equal("Sign-in not checked", AgentsPage.StatusWord(AgentReadiness.SignInNotChecked, false, AgentStatus.Supported));
    }

    [Fact]
    public void The_unchecked_card_and_the_running_scan_do_not_share_a_word()
    {
        // One function decides which of the two facts a card may state, and the words must stay different, because a person reading
        // "Checking" is told to wait and a person reading "Sign-in not checked" is told there is a step to take.
        Assert.Equal(AgentReadiness.Checking, AgentsPage.UncheckedReadiness(scanAnswered: false));
        Assert.Equal(AgentReadiness.SignInNotChecked, AgentsPage.UncheckedReadiness(scanAnswered: true));
        var beforeTheAnswer = AgentsPage.StatusWord(AgentsPage.UncheckedReadiness(scanAnswered: false), true, AgentStatus.Supported);
        var afterTheAnswer = AgentsPage.StatusWord(AgentsPage.UncheckedReadiness(scanAnswered: true), true, AgentStatus.Supported);
        Assert.Equal("Checking", beforeTheAnswer);
        Assert.Equal("Sign-in not checked", afterTheAnswer);
        Assert.NotEqual(beforeTheAnswer, afterTheAnswer);
        // The badge the person sees while the app is working also reads "Checking": same word, different fact, so the member that
        // carries "nobody has answered yet" is not named for the busy state.
        Assert.NotEqual("Checking", AgentsPage.StatusWord(AgentReadiness.SignInNotChecked, true, AgentStatus.Supported));
    }

    [Fact]
    public void The_card_face_does_not_say_Connected_or_Installed_any_more()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var page = File.ReadAllText(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Pages", "AgentsPage.cs"));
        Assert.DoesNotContain("Kit.Badge(busy ? \"Checking...\"", page);
        Assert.DoesNotContain("\"Installed · check sign-in\"", page);
        Assert.Contains("StatusWord(readiness, installed, status)", page);
    }
}
