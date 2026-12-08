using Trex.Core.Orchestration;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The approval card has to say how long the person has been waited on, from the first minute. An approval that expires after thirty
/// minutes without ever having shown the wait is the same bug as one that expires silently: nobody saw it coming.
/// </summary>
public sealed class ApprovalWaitCaptionTests
{
    private static PendingRuntimeApproval Approval(DateTimeOffset since) => new("approval-1",
        new ApprovalRequest("Run tests", "dotnet test", ["Fixture"]) { Risk = ApprovalRisk.LocalExecution, Payload = "dotnet test" }, "project", "session-1")
    { Since = since };

    [Fact]
    public void The_card_says_since_when_the_person_has_been_waited_on()
    {
        var since = new DateTimeOffset(2026, 12, 8, 21, 4, 0, TimeSpan.Zero);
        Assert.Equal("Waiting for you since " + since.ToLocalTime().ToString("HH:mm"), PermissionsView.WaitCaption(Approval(since)));
    }

    [Fact]
    public void A_new_approval_starts_the_wait_now_not_at_some_fixed_or_stale_time()
    {
        var before = DateTimeOffset.UtcNow;
        var pending = new PendingRuntimeApproval("approval-2",
            new ApprovalRequest("Run tests", "dotnet test", ["Fixture"]) { Risk = ApprovalRisk.LocalExecution, Payload = "dotnet test" }, "project", "session-1");
        Assert.InRange(pending.Since, before, DateTimeOffset.UtcNow);
    }
}
