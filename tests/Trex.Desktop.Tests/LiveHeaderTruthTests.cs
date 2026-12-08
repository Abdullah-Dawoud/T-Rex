using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The findings about the live header telling a person something false about work that is running.
/// </summary>
public sealed class LiveHeaderTruthTests
{
    [Fact]
    public void An_approval_from_another_chat_is_named_as_such_and_not_counted_here()
    {
        Assert.Equal("Needs your approval", HomeLiveView.ApprovalLine(mine: 1, elsewhere: 2, question: false));
        Assert.Equal("Needs your approval in another chat", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 2, question: false));
        Assert.Equal("Reply to the question below to continue.", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 0, question: true));
        Assert.Equal("", HomeLiveView.ApprovalLine(mine: 0, elsewhere: 0, question: false));
    }
}
