using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 83: outside paths past the tenth were dropped with Take(10) and no trace. The ones not read are now named to the
/// user (timeline) and to the agents (prompt note).
/// </summary>
public sealed class OutsidePathLimitTests
{
    [Fact]
    public void A_request_naming_twelve_outside_files_reports_the_two_that_were_skipped()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-outside-limit-" + Guid.NewGuid().ToString("N"));
        var files = Enumerable.Range(1, 12).Select(index => Path.Combine(root, $"file{index:D2}.txt")).ToList();
        var request = "Compare these files: " + string.Join(" ", files);

        var paths = OutsideReadPolicy.PathsIn(request, project: null);
        Assert.Equal(12, paths.Count);
        var notRead = RequestEngine.OutsidePathsNotRead(paths);
        Assert.Equal(2, notRead.Count);
        Assert.EndsWith("file11.txt", notRead[0], StringComparison.Ordinal);
        Assert.EndsWith("file12.txt", notRead[1], StringComparison.Ordinal);
        Assert.Empty(RequestEngine.OutsidePathsNotRead(paths.Take(10).ToList()));
    }

    [Fact]
    public void The_skipped_paths_reach_the_timeline_and_the_agent_note()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "Trex.Core", "Orchestration", "RequestEngine.OutsideReads.cs"));
        var at = source.IndexOf("OutsidePathsNotRead(paths) is { Count: > 0 } notRead", StringComparison.Ordinal);
        Assert.True(at > 0);
        var block = source[at..source.IndexOf("foreach (var path in paths.Take(MaxOutsidePaths))", at, StringComparison.Ordinal)];
        Assert.Contains("AddTimeline(TimelineKind.Warning", block);
        Assert.Contains("Note(", block);
    }
}
