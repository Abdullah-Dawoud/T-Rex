using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 74 put a Pause/Resume toggle in the composer. Main's decision at 09:45 replaced it: one control, and it says Stop, because two
/// words for one action is the same defect as two words for one state. Pause and resume stay in the workspace (the panel and any later
/// capability use them), and if pause-and-resume becomes real it goes behind the Stop control, not beside it.
/// </summary>
public sealed class PauseAndResumeTests
{
    [Fact]
    public void The_composer_carries_one_control_and_it_stops()
    {
        var page = Read("Pages", "HomePage.cs");
        Assert.DoesNotContain("Workspace.Pause()", page);
        Assert.DoesNotContain("Workspace.Resume()", page);
        Assert.DoesNotContain("paused ? \"Resume\" : \"Pause\"", page);
        Assert.Contains("StopRunAsync", page);
        // The capability itself is still there for the workspace to use; only the second composer control is gone.
        var workspace = Read("Workspace.cs");
        Assert.Contains("public void Pause()", workspace);
        Assert.Contains("public void Resume()", workspace);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
