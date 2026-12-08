using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The activity list groups rows by a category label, and a label that says a person is being waited on must not outlive the wait.
/// </summary>
public sealed class ApprovalCategoryTests
{
    [Fact]
    public void A_row_that_is_still_waiting_reads_as_waiting()
    {
        var waiting = new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, State = "Waiting" };
        Assert.Equal("Waiting for approval", ActivityProjection.Category(waiting));
    }

    [Theory]
    [InlineData("Denied")]
    [InlineData("Allowed")]
    [InlineData("Expired")]
    public void A_row_about_a_finished_approval_does_not_read_as_waiting(string state)
    {
        var answered = new RuntimeEvent { Kind = RuntimeEventKind.ApprovalRequired, State = state };
        Assert.Equal("Approval answered", ActivityProjection.Category(answered));
    }
}
