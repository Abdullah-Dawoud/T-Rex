using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The headline used to be a switch on the phase word, so renaming a word in the status text silently removed a sentence
/// from the screen without failing anything. It decides on the stage now, and this guards both halves of that: every
/// stage either has a sentence or is one the caller deliberately answers from the run's evidence.
/// </summary>
public sealed class WorkflowPhaseHeadlineTests
{
    [Fact]
    public void Every_stage_is_decided_about()
    {
        foreach (var stage in Enum.GetValues<WorkflowStage>())
        {
            var sentence = WorkflowPhaseHeadline.For(stage);
            if (WorkflowPhaseHeadline.LeftToEvidence.Contains(stage)) continue;
            Assert.False(string.IsNullOrWhiteSpace(sentence), $"{stage} has no sentence and is not left to the run's evidence");
        }
    }

    [Fact]
    public void A_stage_the_caller_answers_never_gets_a_generic_sentence()
    {
        foreach (var stage in WorkflowPhaseHeadline.LeftToEvidence)
            Assert.Equal("", WorkflowPhaseHeadline.For(stage));
    }

    [Fact]
    public void The_sentence_does_not_read_the_phase_word()
    {
        // Two stages whose words are produced from different places still get their own sentences, and the same stage
        // gives the same sentence whatever the run's status was: the function never sees the word.
        Assert.NotEqual(WorkflowPhaseHeadline.For(WorkflowStage.Failed), WorkflowPhaseHeadline.For(WorkflowStage.Cancelled));
        Assert.NotEqual(WorkflowPhaseHeadline.For(WorkflowStage.ReviewNeeded), WorkflowPhaseHeadline.For(WorkflowStage.Reviewing));
    }

    [Fact]
    public void A_stop_the_agent_has_not_confirmed_says_so()
    {
        var asked = WorkflowPhaseHeadline.For(WorkflowStage.Stopping);
        var unconfirmed = WorkflowPhaseHeadline.For(WorkflowStage.Stopping, stopUnconfirmed: true);
        Assert.NotEqual(asked, unconfirmed);
        Assert.Contains("not confirmed", unconfirmed);
    }

    [Fact]
    public void A_finished_run_with_saved_files_points_at_them()
    {
        Assert.Equal("Review the result below", WorkflowPhaseHeadline.For(WorkflowStage.Completed));
        Assert.Contains("1 file saved", WorkflowPhaseHeadline.For(WorkflowStage.Completed, savedFiles: 1));
        Assert.Contains("3 files saved", WorkflowPhaseHeadline.For(WorkflowStage.Completed, savedFiles: 3));
    }
}
