using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 82: Undo restored project files without asking, so it could delete changes the reader had made
/// in those files. The warning now follows the choice.
/// </summary>
public sealed class UndoKeepsFilesTests
{
    [Fact]
    public void Keeping_the_files_is_described_as_keeping_them()
    {
        var keep = HomePage.ConsequenceText(2, restoreFiles: false, keepFiles: true);
        Assert.Contains("Project files stay as they are now", keep);
        Assert.DoesNotContain("go back to how they were", keep);
        Assert.Contains("2 turns will be deleted", keep);
    }

    [Fact]
    public void Restoring_the_files_still_warns_about_the_changes_it_removes()
    {
        var restore = HomePage.ConsequenceText(1, restoreFiles: true, keepFiles: true);
        Assert.Contains("Project files go back to how they were", restore);
        Assert.Contains("including changes you made yourself", restore);
        Assert.Contains("1 turn will be deleted", restore);
    }

    [Fact]
    public void Without_saved_files_the_warning_is_only_about_the_turns()
    {
        var none = HomePage.ConsequenceText(3, restoreFiles: false, keepFiles: false);
        Assert.Contains("3 turns will be deleted", none);
        Assert.DoesNotContain("Project files", none);
    }
}
