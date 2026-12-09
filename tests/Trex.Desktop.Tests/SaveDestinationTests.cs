using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 4: typing a folder path into Save Copy's name field produced "Could not save output / Access to the path '/tmp.txt' is denied" - the folder was
/// taken as a file name, the extension was appended to it, and the message named a file nobody typed.
/// </summary>
public sealed class SaveDestinationTests
{
    [Fact]
    public void A_folder_typed_into_the_name_field_saves_inside_it_instead_of_failing_on_a_path_nobody_typed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-save-dest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // The picker appends the default extension to whatever was typed, so the folder comes back as "<folder>.txt".
            Assert.Equal(Path.Combine(folder, "r24a.txt"), Trex.Desktop.Pages.WorkspacePanel.ResolveSaveDestination(folder + ".txt", "r24a", "txt"));
            // A real file name is left exactly as the person typed it, so the guard cannot move a save they did mean.
            Assert.Equal(Path.Combine(folder, "chosen.txt"),
                Trex.Desktop.Pages.WorkspacePanel.ResolveSaveDestination(Path.Combine(folder, "chosen.txt"), "r24a", "txt"));
            // A folder typed with no extension appended is the folder too.
            Assert.Equal(Path.Combine(folder, "r24a.txt"), Trex.Desktop.Pages.WorkspacePanel.ResolveSaveDestination(folder, "r24a", "txt"));
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_save_dialog_opens_on_the_project_or_Downloads_and_never_on_the_artifact_store()
    {
        // The tester pressed Save without touching anything and the copy landed in ~/.cache/trex/artifact-versions-v1 among 36 hash-named files.
        var root = Path.Combine(Path.GetTempPath(), "trex-save-start-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var home = Path.Combine(root, "home");
        var downloads = Path.Combine(home, "Downloads");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(downloads);
        var store = Path.Combine(home, ".cache", "trex", "artifact-versions-v1");
        Directory.CreateDirectory(store);
        try
        {
            Assert.Equal(project, Trex.Desktop.Pages.WorkspacePanel.SaveStartFolder(project, home));
            Assert.Equal(downloads, Trex.Desktop.Pages.WorkspacePanel.SaveStartFolder(null, home));
            // A project folder that has gone away falls back to Downloads rather than to the store.
            Assert.Equal(downloads, Trex.Desktop.Pages.WorkspacePanel.SaveStartFolder(Path.Combine(root, "gone"), home));
            Assert.NotEqual(store, Trex.Desktop.Pages.WorkspacePanel.SaveStartFolder(null, home));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
