using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 106: any live message whose last word was "status" or "progress" was answered with a status report and never
/// reached the agents. Only a message that asks about the run is a status inquiry now.
/// </summary>
public sealed class SteeringStatusWordTests
{
    [Theory]
    [InlineData("status?", true)]
    [InlineData("status", true)]
    [InlineData("Progress?", true)]
    [InlineData("status update", true)]
    [InlineData("what's the progress?", true)]
    [InlineData("fix the build status", false)]
    [InlineData("save your progress", false)]
    [InlineData("show the order status", false)]
    [InlineData("add a progress bar and track progress", false)]
    public void Only_a_question_about_the_run_is_a_status_inquiry(string message, bool status) =>
        Assert.Equal(status, RequestEngine.IsStatusInquiry(message));
}
