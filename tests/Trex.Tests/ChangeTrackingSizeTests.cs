using Trex.Core.Projects;

namespace Trex.Tests;

/// <summary>
/// Work order item 138: the change-tracking step read every changed or added file whole, with no size check, so a task that wrote a
/// very large file made routine change tracking load all of it. The baseline's per-file limit now applies to that read too.
/// </summary>
public sealed class ChangeTrackingSizeTests
{
    [Fact]
    public void A_very_large_written_file_is_a_change_without_a_line_diff()
    {
        using var sandbox = new Sandbox("change-size");
        var root = sandbox.Project;
        File.WriteAllText(Path.Combine(root, "small.txt"), "a\n");
        var before = ProjectScanner.List(root);
        var baseline = TextBaseline.Capture(root, before);
        var large = Path.Combine(root, "large.txt");
        File.WriteAllText(large, new string('x', (int)TextBaseline.MaxFileBytes + 1024) + "\n");
        File.WriteAllText(Path.Combine(root, "new.txt"), "one\ntwo\n");

        var changes = baseline.Describe(ProjectScanner.Diff(before, ProjectScanner.List(root))).ToDictionary(change => change.Path);

        Assert.Equal("added", changes["large.txt"].Kind);
        Assert.Null(changes["large.txt"].Added);
        Assert.Null(changes["large.txt"].Removed);
        Assert.Equal(2, changes["new.txt"].Added);
        Assert.Null(TextBaseline.ReadText(large));
    }

    [Fact]
    public void A_file_at_the_limit_is_still_read()
    {
        using var sandbox = new Sandbox("change-size-limit");
        var path = Path.Combine(sandbox.Project, "edge.txt");
        File.WriteAllText(path, new string('y', (int)TextBaseline.MaxFileBytes));
        Assert.Equal((int)TextBaseline.MaxFileBytes, TextBaseline.ReadText(path)!.Length);
    }
}
