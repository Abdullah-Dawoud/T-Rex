using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 20 and the joining test it needs: the phase is decided as a value in one place, and the words a screen prints are produced by the
/// same function. A screen that compared the words instead went silent the day a word changed - which is how a finished run came to read as
/// "Stopped after", and how a failed run lost its warning brush.
/// </summary>
public sealed class WorkflowStageTests
{
    [Fact]
    public void A_failed_session_is_the_failed_stage_and_prints_the_status_word()
    {
        var (stage, label) = WorkflowPhase.Describe(new Session { Status = SessionStatus.Failed }, [], live: false);
        Assert.Equal(WorkflowStage.Failed, stage);
        // The join: the label the screen prints is the one the stage was decided from, not a copy of it.
        Assert.Equal(SessionStatusText.Label(SessionStatus.Failed), label);
        Assert.True(WorkflowPhase.IsFailure(stage));
    }

    [Fact]
    public void A_status_that_needs_review_is_a_failure_stage()
    {
        foreach (var status in new[] { SessionStatus.Partial, SessionStatus.Unverified })
        {
            var (stage, _) = WorkflowPhase.Describe(new Session { Status = status }, [], live: false);
            Assert.Equal(WorkflowStage.ReviewNeeded, stage);
            Assert.True(WorkflowPhase.IsFailure(stage));
        }
    }

    [Fact]
    public void Every_status_has_a_stage_so_a_new_one_cannot_arrive_as_an_ordinary_row()
    {
        foreach (var status in Enum.GetValues<SessionStatus>())
        {
            var (stage, label) = WorkflowPhase.Describe(new Session { Status = status }, [], live: false);
            Assert.True(stage != WorkflowStage.Unknown,
                $"{status} has no stage; the screen would print \"{label}\" as an ordinary state instead of saying it does not recognise it.");
        }
    }

    [Fact]
    public void An_unrecognised_phase_is_its_own_words_and_is_not_a_failure()
    {
        // The two halves of the unknown branch: it has words of its own, and it is not silently treated as a failure or as a success.
        Assert.False(string.IsNullOrWhiteSpace(WorkflowPhase.Unrecognised));
        Assert.False(WorkflowPhase.IsFailure(WorkflowStage.Unknown));
        Assert.False(WorkflowPhase.IsWaiting(WorkflowStage.Unknown));
    }
}
