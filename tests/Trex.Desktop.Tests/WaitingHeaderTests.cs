using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A chat waiting for an answer showed the live header "Working" with a Stop button and a frozen clock while the row beside it said
/// "waiting for your answer". One moment cannot be two things.
/// </summary>
public sealed class WaitingHeaderTests
{
    [Theory]
    [InlineData(SessionStatus.WaitingForInput, "Needs your answer")]
    [InlineData(SessionStatus.WaitingForApproval, "Needs your approval")]
    public void A_chat_waiting_for_a_person_is_not_working(SessionStatus status, string label)
    {
        var header = LiveHeaderState.From(status, stalled: false, "36 s");

        Assert.Equal(label, header.Label);
        Assert.False(header.StopVisible);
        Assert.False(header.Animating);
    }

    [Fact]
    public void A_running_chat_still_reads_working_with_a_stop()
    {
        var header = LiveHeaderState.From(SessionStatus.Running, stalled: false, "");

        Assert.Equal("Working", header.Label);
        Assert.True(header.StopVisible);
    }
}
