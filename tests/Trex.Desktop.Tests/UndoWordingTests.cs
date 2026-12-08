using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Findings 224 and 233: the same undo had three names ("snapshot kept for Undo", "Undo changes", "Keep my file
/// changes"), and a group header read "backend-dev · 12 calls · 3.4s".
/// </summary>
public sealed class UndoWordingTests
{
    [Fact]
    public void The_undo_has_one_name_on_every_surface()
    {
        Assert.Contains("Kit.Button(\"Undo\",", Read("Pages", "SessionsPage.cs"));
        Assert.Contains("Kit.Button(\"Undo\",", Read("Pages", "HomePage.cs"));
        Assert.DoesNotContain("\"Undo changes\"", Read("Pages", "SessionsPage.cs"));
        Assert.DoesNotContain("\"Undo changes\"", Read("Pages", "HomePage.cs"));
        Assert.Contains("Keep my changes when I undo", Read("Pages", "HomePage.Rewind.cs"));
        Assert.Contains("You can undo this from Activity", Read("Pages", "RuntimeDetailsView.Blocks.cs"));
        Assert.DoesNotContain("snapshot kept", Read("Pages", "RuntimeDetailsView.Blocks.cs"));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
