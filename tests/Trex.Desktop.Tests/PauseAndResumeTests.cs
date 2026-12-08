using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 74: pause and resume were implemented in the engine and reachable only from the workspace panel, so the
/// composer - where a person holds a run - had neither. The one control there toggles, so a paused run can be let go
/// again without hunting for the panel.
/// </summary>
public sealed class PauseAndResumeTests
{
    [Fact]
    public void The_composer_can_pause_and_resume_the_run()
    {
        var page = Read("Pages", "HomePage.cs");
        Assert.Contains("Workspace.Resume()", page);
        Assert.Contains("Workspace.Pause()", page);
        Assert.Contains("paused ? \"Resume\" : \"Pause\"", page);
        Assert.Contains("paused ? Icons.Play : Icons.Pause", page);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
