using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>On a chat without a project the first line of Details and every tool line carried the 32-character id of the folder T-Rex made for it.</summary>
public sealed class WorkspaceFolderReadingTests
{
    private const string Id = "50a2000efcd44287973c99f0190b98d4";

    [Fact]
    public void The_owned_workspace_reads_as_the_temporary_workspace_folder_wherever_it_appears()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Path.Combine(home, ".local", "share", "trex", "workspaces", Id);
        foreach (var line in new[]
        {
            $"In {path} create a file named r20a.txt containing exactly one line: hello r20a.",
            $"bash: ls -la {path}",
            $"write: {path}/r20a.txt",
            $"read: ~/.local/share/trex/workspaces/{Id}/r20a.txt",
        })
        {
            var read = Redactor.ForReading(line);
            Assert.DoesNotContain(Id, read);
            Assert.DoesNotContain(home, read);
            Assert.Contains("the temporary workspace folder", read);
        }
        Assert.Equal("In the temporary workspace folder create a file", Redactor.ForReading($"In {path} create a file"));
        Assert.Equal("write: the temporary workspace folder/r20a.txt", Redactor.ForReading($"write: {path}/r20a.txt"));
    }

    [Fact]
    public void A_real_project_path_and_shared_diagnostics_keep_their_names()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var project = Path.Combine(home, "work", "my-project");
        Assert.Equal("~/work/my-project".Replace('/', Path.DirectorySeparatorChar), Redactor.ForReading(project));
        // Shared diagnostics keep the id: support may need it.
        Assert.Contains(Id, Redactor.ForSharing(Path.Combine(home, ".local", "share", "trex", "workspaces", Id)));
    }
}
