using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A failed step has to say which step it was and what happened. The row used to be titled "A step needs attention" with no
/// summary, so a person was told that something was wrong and nothing else.
/// </summary>
public sealed class FailedStepNamesTheStepTests
{
    [Fact]
    public void A_failed_step_is_named_after_the_step_and_carries_the_reason()
    {
        var group = new ActivityGroup("Setup", "Install eSpeak NG", new[]
        {
            new RuntimeEvent { Kind = RuntimeEventKind.Error, Title = "Install eSpeak NG", Detail = "The installer exited with code 1.", State = "Failed" },
        });

        var step = HomeLiveProjection.Step(group);

        Assert.Equal("Install eSpeak NG", step.Title);
        Assert.Equal("The installer exited with code 1.", step.Summary);
        Assert.True(step.Problem);
    }

    [Fact]
    public void An_error_with_no_title_of_its_own_still_says_a_step_needs_attention()
    {
        var group = new ActivityGroup("Setup", "", new[]
        {
            new RuntimeEvent { Kind = RuntimeEventKind.Error, State = "Failed" },
        });

        var step = HomeLiveProjection.Step(group);

        Assert.Equal("A step needs attention", step.Title);
        Assert.True(step.Problem);
    }
}
