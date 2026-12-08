using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The undo that could not put files back used to refuse for the person. It offers the same undo without the files, and the consequence
/// sits in the sentence and on the button rather than in a tooltip, so the choice is informed.
/// </summary>
public sealed class UndoWithoutFilesTests
{
    [Fact]
    public void The_offer_names_the_removal_and_states_what_stays_behind()
    {
        var message = UndoWithoutFiles.Message("These turns changed 2 files, but there is no saved snapshot to put back.");

        // The reason comes first, in T-Rex's own words, unchanged.
        Assert.StartsWith("These turns changed 2 files", message);
        Assert.Contains("without restoring the files", UndoWithoutFiles.Confirm);
        // The consequence is a sentence the person reads before clicking, not a tooltip.
        Assert.Contains("files stay exactly as they are now", message);
        Assert.Contains("only the messages are removed", message);
        Assert.Equal("Cancel", UndoWithoutFiles.Cancel);
        Assert.DoesNotContain("tooltip", message, StringComparison.OrdinalIgnoreCase);
    }
}
