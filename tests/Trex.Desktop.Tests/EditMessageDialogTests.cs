using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The dialog's only button used to say "Save and run", which described neither the deletion nor the file restore. The path that deletes work now says
/// what it does, with the real number, and says that it cannot be undone.
/// </summary>
public sealed class EditMessageDialogTests
{
    [Fact]
    public void The_delete_path_states_the_number_the_files_and_that_it_cannot_be_undone()
    {
        var text = HomePage.EditReplaceNote(3, files: true);
        Assert.Contains("3 turns will be deleted", text);
        Assert.Contains("unless you keep your changes", text);
        Assert.Contains("cannot be undone", text);
    }

    [Fact]
    public void One_turn_is_not_called_turns_and_a_chat_without_a_project_does_not_mention_files()
    {
        var text = HomePage.EditReplaceNote(1, files: false);
        Assert.Contains("1 turn will be deleted", text);
        Assert.DoesNotContain("Project files", text);
    }
}
